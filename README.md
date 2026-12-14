# ED Explorer Cloud Bridge

Pont local non officiel qui affiche le Cloud ÉcoleDirecte dans l’Explorateur de fichiers Windows comme lecteur réseau `Z:`. Il prend en charge la consultation, l’envoi de fichiers, la création de dossiers et la suppression.

## Avant de commencer

- Projet communautaire non affilié à ÉcoleDirecte. Il utilise une API non officielle qui peut changer ou cesser de fonctionner.
- Chaque personne doit utiliser son propre compte ÉcoleDirecte sur son ordinateur. Ne partagez jamais vos identifiants avec le projet ou la classe.
- Le programme garde les identifiants sur le PC, chiffrés pour le compte Windows courant. Le fichier d’identifiants n’est ni portable ni à publier.
- La suppression depuis `Z:` agit directement sur le Cloud ÉcoleDirecte et ne passe pas par la Corbeille Windows.
- Aucun exécutable précompilé n’est fourni. Le script local `build-tray.cmd` compile l’application à partir du code source.

## Installation sous Windows 11

1. Téléchargez le dépôt depuis GitHub et décompressez-le dans un dossier permanent.
2. Installez Node.js 20 ou plus récent depuis le site officiel de Node.js.
3. Ouvrez PowerShell dans le dossier décompressé et installez les dépendances :

   ```powershell
   npm.cmd ci --ignore-scripts
   ```

4. Double-cliquez sur `build-tray.cmd`. Il crée `EDExplorerTray.exe` localement à partir de `EdExplorerTray.cs`.
5. Lancez `EDExplorerTray.exe`. Au premier démarrage, saisissez vos identifiants dans la fenêtre de connexion. Ils sont enregistrés localement par Windows DPAPI. Si ÉcoleDirecte affiche un QCM, répondez vous-même dans la fenêtre qui s’ouvre.
6. Quand le pont est prêt, il essaie de connecter le lecteur `Z:`. Si cette lettre est déjà utilisée, libérez-la ou choisissez une autre lettre dans le code avant de lancer le programme.

## Lancement automatique à l’ouverture de session

Créez un raccourci vers `EDExplorerTray.exe`, puis ouvrez le dossier de démarrage avec `Windows + R`, tapez `shell:startup` et placez-y le raccourci. Le pont fonctionne sur le PC de l’utilisateur et se connecte à ÉcoleDirecte lorsque Windows et Internet sont disponibles.

## Fichiers personnels et GitHub

Le dépôt ne doit contenir aucun mot de passe, fichier `credentials.xml` ou `credentials.dat`, fichier `.env`, journal d’exécution, dossier `node_modules` ou exécutable compilé. Le fichier `.gitignore` les exclut. Vérifiez la liste des fichiers avant chaque publication : ne copiez jamais les fichiers de `%APPDATA%\ED-Explorer` ni de `%LOCALAPPDATA%\ED-Explorer`.

Le pont écoute uniquement sur `127.0.0.1` : il n’ouvre pas le Cloud aux autres ordinateurs du réseau. Chaque camarade doit installer et lancer sa propre copie avec ses propres identifiants.

## Attribution

Le client `edapi-client.js` est dérivé du dépôt communautaire `Satanas1275/ecoledirecte-api`. Son avis de licence MIT est conservé dans `LICENSE`. Voir aussi `NOTICE.md`.
