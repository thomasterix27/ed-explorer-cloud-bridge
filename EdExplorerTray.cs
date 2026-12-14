using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace EdExplorerTray
{
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem statusItem;
        private readonly Control dispatcher;
        private Process bridge;
        private string logPath;
        private string errorLogPath;
        private string baseDirectory;
        private bool closing;

        internal TrayContext()
        {
            baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            string logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ED-Explorer", "logs");
            Directory.CreateDirectory(logs);
            logPath = Path.Combine(logs, "bridge.log");
            errorLogPath = Path.Combine(logs, "bridge-error.log");

            dispatcher = new Control();
            dispatcher.CreateControl();
            IntPtr dispatcherHandle = dispatcher.Handle;

            ContextMenuStrip menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("Démarrage…") { Enabled = false };
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Redémarrer le pont", null, delegate { StopBridge(); StartBridge(); });
            menu.Items.Add("Changer les identifiants", null, delegate { ChangeCredentials(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter", null, delegate { ExitThread(); });

            tray = new NotifyIcon();
            tray.Icon = SystemIcons.Application;
            tray.Text = "ÉcoleDirecte Cloud";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { MessageBox.Show("Le pont ÉcoleDirecte fonctionne en arrière-plan. Utilise le menu de l’icône pour le redémarrer ou le quitter.", "ÉcoleDirecte Cloud", MessageBoxButtons.OK, MessageBoxIcon.Information); };
            StartBridge();
        }

        private void SetStatus(string text)
        {
            if (closing) return;
            if (dispatcher.InvokeRequired)
            {
                dispatcher.BeginInvoke(new Action<string>(SetStatus), text);
                return;
            }
            statusItem.Text = text;
            tray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
        }

        private static string CredentialPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ED-Explorer", "credentials.dat"); }
        }

        private static byte[] Entropy
        {
            get { return Encoding.UTF8.GetBytes("ED-Explorer credentials v1"); }
        }

        private string[] LoadCredentials()
        {
            if (File.Exists(CredentialPath))
            {
                try
                {
                    byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(CredentialPath), Entropy, DataProtectionScope.CurrentUser);
                    string value = Encoding.UTF8.GetString(plain);
                    int split = value.IndexOf('\n');
                    if (split > 0) return new string[] { value.Substring(0, split), value.Substring(split + 1) };
                }
                catch { }
            }

            string oldPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ED-Explorer", "credentials.xml");
            if (File.Exists(oldPath))
            {
                try
                {
                    XmlDocument xml = new XmlDocument();
                    xml.Load(oldPath);
                    XmlNode userNode = xml.SelectSingleNode("//*[local-name()='S' and @N='UserName']");
                    XmlNode passNode = xml.SelectSingleNode("//*[local-name()='SS' and @N='Password']");
                    if (userNode != null && passNode != null)
                    {
                        string user = userNode.InnerText;
                        byte[] blob = HexToBytes(passNode.InnerText.Trim());
                        string password = TryUnprotectPowerShell(blob);
                        if (!String.IsNullOrEmpty(user) && password != null)
                        {
                            SaveCredentials(user, password);
                            return new string[] { user, password };
                        }
                    }
                }
                catch { }
            }

            using (CredentialForm form = new CredentialForm())
            {
                if (form.ShowDialog() != DialogResult.OK) return null;
                SaveCredentials(form.UserName, form.Password);
                return new string[] { form.UserName, form.Password };
            }
        }

        private static string TryUnprotectPowerShell(byte[] blob)
        {
            int[] offsets = new int[] { 4, 0 };
            foreach (int offset in offsets)
            {
                if (blob.Length <= offset) continue;
                try
                {
                    byte[] part = new byte[blob.Length - offset];
                    Buffer.BlockCopy(blob, offset, part, 0, part.Length);
                    byte[] clear = ProtectedData.Unprotect(part, null, DataProtectionScope.CurrentUser);
                    return Encoding.Unicode.GetString(clear).TrimEnd('\0');
                }
                catch { }
            }
            return null;
        }

        private static byte[] HexToBytes(string hex)
        {
            if (hex.Length % 2 != 0) throw new FormatException("Clixml password is not valid hex.");
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static void SaveCredentials(string user, string password)
        {
            string folder = Path.GetDirectoryName(CredentialPath);
            Directory.CreateDirectory(folder);
            byte[] plain = Encoding.UTF8.GetBytes(user + "\n" + password);
            byte[] protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(CredentialPath, protectedBytes);
            Array.Clear(plain, 0, plain.Length);
        }

        private void ChangeCredentials()
        {
            using (CredentialForm form = new CredentialForm())
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                SaveCredentials(form.UserName, form.Password);
            }
            StopBridge();
            StartBridge();
        }

        private static string FindNode()
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string folder in path.Split(Path.PathSeparator))
            {
                if (String.IsNullOrWhiteSpace(folder)) continue;
                string candidate = Path.Combine(folder.Trim('"'), "node.exe");
                if (File.Exists(candidate)) return candidate;
            }
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            if (File.Exists(fallback)) return fallback;
            throw new FileNotFoundException("node.exe introuvable. Vérifie que Node.js est installé.");
        }

        private void StartBridge()
        {
            if (bridge != null && !bridge.HasExited) return;
            try
            {
                if (!File.Exists(Path.Combine(baseDirectory, "ed-webdav.js"))) throw new FileNotFoundException("ed-webdav.js introuvable dans le dossier de l’application.");
                string[] credentials = LoadCredentials();
                if (credentials == null) { SetStatus("ÉcoleDirecte Cloud : arrêtée"); return; }

                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = FindNode();
                info.Arguments = "\"ed-webdav.js\"";
                info.WorkingDirectory = baseDirectory;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardInput = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.EnvironmentVariables["ED_USER"] = credentials[0];
                info.EnvironmentVariables["ED_PASS"] = credentials[1];
                info.EnvironmentVariables["ED_GUI_PROMPTS"] = "1";

                bridge = new Process();
                bridge.StartInfo = info;
                bridge.EnableRaisingEvents = true;
                bridge.OutputDataReceived += OnOutput;
                bridge.ErrorDataReceived += OnError;
                bridge.Exited += OnExited;
                bridge.Start();
                bridge.BeginOutputReadLine();
                bridge.BeginErrorReadLine();
                SetStatus("ÉcoleDirecte Cloud : connexion…");
            }
            catch (Exception ex)
            {
                Append(errorLogPath, DateTime.Now.ToString("s") + " " + ex.Message);
                SetStatus("ÉcoleDirecte Cloud : erreur");
                tray.ShowBalloonTip(8000, "ÉcoleDirecte Cloud", ex.Message, ToolTipIcon.Error);
            }
        }

        private void OnOutput(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            if (e.Data.StartsWith("ED_GUI_PROMPT:"))
            {
                string encoded = e.Data.Substring("ED_GUI_PROMPT:".Length);
                string prompt;
                try { prompt = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
                catch (Exception ex) { Append(errorLogPath, "QCM illisible : " + ex.Message); return; }
                dispatcher.BeginInvoke(new Action(delegate { ShowQcm(prompt); }));
                return;
            }

            Append(logPath, e.Data);
            if (e.Data.IndexOf("Pont WebDAV local prêt", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                dispatcher.BeginInvoke(new Action(delegate { BridgeReady(); }));
            }
        }

        private void OnError(object sender, DataReceivedEventArgs e)
        {
            if (e.Data != null) Append(errorLogPath, e.Data);
        }

        private void OnExited(object sender, EventArgs e)
        {
            Process exited = sender as Process;
            if (closing) return;
            dispatcher.BeginInvoke(new Action(delegate
            {
                if (!closing && Object.ReferenceEquals(bridge, exited)) SetStatus("ÉcoleDirecte Cloud : arrêtée");
            }));
        }

        private void ShowQcm(string prompt)
        {
            Process current = bridge;
            if (current == null || current.HasExited) return;
            using (QcmForm form = new QcmForm(prompt))
            {
                if (form.ShowDialog() == DialogResult.OK)
                {
                    try { current.StandardInput.WriteLine(form.Answer); current.StandardInput.Flush(); }
                    catch (Exception ex) { Append(errorLogPath, "Réponse QCM non transmise : " + ex.Message); }
                }
                else
                {
                    StopBridge();
                }
            }
        }

        private void BridgeReady()
        {
            SetStatus("ÉcoleDirecte Cloud : prêt");
            string current = RunNet("use Z:");
            if (current.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0 && current.IndexOf("8787", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                RunNet("use Z: /delete /y");
                current = "";
            }
            if (String.IsNullOrWhiteSpace(current) || current.IndexOf("System error 2250", StringComparison.OrdinalIgnoreCase) >= 0 || current.IndexOf("introuvable", StringComparison.OrdinalIgnoreCase) >= 0 || current.IndexOf("not be found", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string result = RunNet("use Z: http://127.0.0.1:8787/ /persistent:yes");
                Append(logPath, "Connexion Z: " + result.Replace(Environment.NewLine, " ").Trim());
            }
            else if (current.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) < 0)
            {
                tray.ShowBalloonTip(7000, "ÉcoleDirecte Cloud", "Le pont est prêt, mais Z: est déjà utilisé par un autre lecteur.", ToolTipIcon.Warning);
            }
        }

        private static string RunNet(string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "net.exe");
                info.Arguments = arguments;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (Process p = Process.Start(info))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    string error = p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                    return output + error;
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        private static void Append(string path, string value)
        {
            try { File.AppendAllText(path, DateTime.Now.ToString("s") + " " + value + Environment.NewLine, Encoding.UTF8); }
            catch { }
        }

        private void StopBridge()
        {
            Process current = bridge;
            bridge = null;
            if (current != null)
            {
                try
                {
                    if (!current.HasExited) { current.Kill(); current.WaitForExit(3000); }
                    current.Dispose();
                }
                catch { }
            }
            SetStatus("ÉcoleDirecte Cloud : arrêtée");
        }

        protected override void ExitThreadCore()
        {
            closing = true;
            StopBridge();
            tray.Visible = false;
            tray.Dispose();
            dispatcher.Dispose();
            base.ExitThreadCore();
        }
    }

    internal sealed class QcmForm : Form
    {
        private readonly TextBox answerBox;
        internal string Answer { get { return answerBox.Text.Trim(); } }

        internal QcmForm(string prompt)
        {
            Text = "Vérification ÉcoleDirecte";
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Width = 560;
            Height = 410;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            TextBox question = new TextBox();
            question.Multiline = true;
            question.ReadOnly = true;
            question.ScrollBars = ScrollBars.Vertical;
            question.Location = new Point(12, 12);
            question.Size = new Size(520, 285);
            question.Text = prompt;

            Label label = new Label();
            label.Text = "Numéro de la bonne réponse :";
            label.Location = new Point(12, 310);
            label.AutoSize = true;

            answerBox = new TextBox();
            answerBox.Location = new Point(210, 307);
            answerBox.Width = 80;

            Button ok = new Button();
            ok.Text = "Valider";
            ok.Location = new Point(432, 340);
            ok.DialogResult = DialogResult.OK;

            Controls.Add(question);
            Controls.Add(label);
            Controls.Add(answerBox);
            Controls.Add(ok);
            AcceptButton = ok;
            Shown += delegate { Activate(); answerBox.Focus(); };
        }
    }

    internal sealed class CredentialForm : Form
    {
        private readonly TextBox userBox;
        private readonly TextBox passwordBox;
        internal string UserName { get { return userBox.Text.Trim(); } }
        internal string Password { get { return passwordBox.Text; } }

        internal CredentialForm()
        {
            Text = "Connexion ÉcoleDirecte";
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Width = 420;
            Height = 190;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            Label userLabel = new Label { Text = "Identifiant", Left = 12, Top = 18, Width = 90 };
            userBox = new TextBox { Left = 110, Top = 15, Width = 275 };
            Label passwordLabel = new Label { Text = "Mot de passe", Left = 12, Top = 55, Width = 90 };
            passwordBox = new TextBox { Left = 110, Top = 52, Width = 275, UseSystemPasswordChar = true };
            Button ok = new Button { Text = "Enregistrer", Left = 270, Top = 95, Width = 115, DialogResult = DialogResult.OK };
            Button cancel = new Button { Text = "Annuler", Left = 150, Top = 95, Width = 100, DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { userLabel, userBox, passwordLabel, passwordBox, cancel, ok });
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
        }
    }
}
