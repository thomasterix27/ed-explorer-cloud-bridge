import http from 'node:http';
import { createInterface } from 'node:readline/promises';
import { stdin, stdout } from 'node:process';
import { EcoleDirecteClient } from './edapi-client.js';

const PORT = Number(process.env.ED_WEBDAV_PORT || 8787);
const HOST = '127.0.0.1';
const api = new EcoleDirecteClient();
let cloudRoot;
let cloudType;
let cloudId;
let lastTreeLoad = 0;

function ask(question) {
  if (process.env.ED_GUI_PROMPTS === '1') {
    const encoded = Buffer.from(question, 'utf8').toString('base64');
    console.log(`ED_GUI_PROMPT:${encoded}`);
    const rl = createInterface({ input: stdin, output: stdout });
    return rl.question('').finally(() => rl.close());
  }
  const rl = createInterface({ input: stdin, output: stdout });
  return rl.question(question).finally(() => rl.close());
}
function xmlEscape(value = '') {
  return String(value).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;').replaceAll("'", '&apos;');
}
function rootNode(data) {
  if (Array.isArray(data)) {
    const root = data.find(node => node?.libelle === '/' && Array.isArray(node.children));
    if (root) return root;
    return { libelle: 'Mon Cloud', typeRessource: 'folder', children: data, id: '' };
  }
  return data && typeof data === 'object' ? data : null;
}
function isFolder(node) {
  return Array.isArray(node?.children) || String(node?.typeRessource || node?.type || '').toLowerCase().includes('folder');
}
function childrenOf(node) { return Array.isArray(node?.children) ? node.children : []; }
function nodeName(node) { return String(node?.libelle ?? node?.name ?? node?.nom ?? ''); }
function nodeCount(node) { return childrenOf(node).reduce((sum, child) => sum + 1 + nodeCount(child), 0); }
function segments(urlPath) {
  return decodeURIComponent(urlPath.split('?')[0]).split('/').filter(Boolean).map(s => s.replaceAll('\\', ''));
}
function lookup(urlPath) {
  let current = cloudRoot;
  for (const part of segments(urlPath)) {
    current = childrenOf(current).find(n => nodeName(n) === part);
    if (!current) return null;
  }
  return current;
}
function hrefFor(parts) {
  const path = '/' + parts.map(encodeURIComponent).join('/');
  const node = lookup(path);
  return path + (node && isFolder(node) && parts.length ? '/' : '');
}
function mimeType(name) {
  const ext = name.split('.').pop()?.toLowerCase();
  return ({ pdf: 'application/pdf', txt: 'text/plain; charset=utf-8', jpg: 'image/jpeg', jpeg: 'image/jpeg', png: 'image/png', gif: 'image/gif', docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', pptx: 'application/vnd.openxmlformats-officedocument.presentationml.presentation' })[ext] || 'application/octet-stream';
}
function parentFor(urlPath) {
  const parts = segments(urlPath);
  const name = parts.pop();
  const parent = lookup('/' + parts.map(encodeURIComponent).join('/'));
  return { name, parent };
}
async function readRequestBody(req) {
  const chunks = [];
  let total = 0;
  for await (const chunk of req) {
    total += chunk.length;
    if (total > 100 * 1024 * 1024) throw new Error('Fichier trop volumineux (limite locale : 100 Mo).');
    chunks.push(chunk);
  }
  return Buffer.concat(chunks);
}
function apiSucceeded(result) {
  if (result?.code !== 200) throw new Error(result?.message || `ÉcoleDirecte a refusé la modification (code ${result?.code ?? 'inconnu'}).`);
}
function propResponse(node, href) {
  const collection = isFolder(node);
  const size = Number(node?.taille ?? node?.size ?? 0);
  const date = node?.date ? new Date(node.date).toUTCString() : new Date(0).toUTCString();
  return `<d:response><d:href>${xmlEscape(href)}</d:href><d:propstat><d:prop><d:displayname>${xmlEscape(nodeName(node) || 'Mon Cloud')}</d:displayname><d:resourcetype>${collection ? '<d:collection/>' : ''}</d:resourcetype><d:getcontentlength>${collection ? 0 : size}</d:getcontentlength><d:getlastmodified>${xmlEscape(date)}</d:getlastmodified><d:getcontenttype>${collection ? 'httpd/unix-directory' : xmlEscape(mimeType(nodeName(node)))}</d:getcontenttype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>`;
}
function walk(node, parts, depth, out) {
  out.push(propResponse(node, hrefFor(parts)));
  if (!isFolder(node) || depth === 0) return;
  for (const child of childrenOf(node)) {
    const childParts = [...parts, nodeName(child)];
    if (depth > 0) out.push(propResponse(child, hrefFor(childParts)));
    else walk(child, childParts, -1, out);
  }
}
async function loginAndFindCloud() {
  const user = process.env.ED_USER || await ask('Identifiant ÉcoleDirecte : ');
  const pass = process.env.ED_PASS;
  if (!pass) throw new Error('ED_PASS absent. Relance depuis PowerShell avec la variable ED_PASS temporaire.');
  let result = await api.startLogin(user, pass);
  if (result?.code === 250) {
    const qcm = await api.getQcmChallenge();
    const choices = qcm.propositions.map((value, index) => `${index + 1}. ${value}`).join('\n');
    if (process.env.ED_GUI_PROMPTS === '1') console.log('Vérification ÉcoleDirecte demandée. Une fenêtre va s’ouvrir.');
    else {
      console.log(`Vérification ÉcoleDirecte : ${qcm.question}`);
      qcm.propositions.forEach((value, index) => console.log(`${index + 1}. ${value}`));
    }
    const answer = Number(await ask(`Vérification ÉcoleDirecte :\n${qcm.question}\n\n${choices}\n\nChoisis le numéro de la bonne réponse :`));
    if (!Number.isInteger(answer) || answer < 1 || answer > qcm.rawPropositions.length) throw new Error('Choix QCM invalide.');
    const validation = await api.answerQcm(qcm.rawPropositions[answer - 1]);
    result = await api.completeLoginWithQcm(user, pass, validation);
  }
  if (result?.code !== 200) throw new Error(`Connexion ÉcoleDirecte refusée (code ${result?.code ?? 'inconnu'}).`);
  const account = result.data?.accounts?.find(a => a.typeCompte === 'E');
  if (!account?.id) throw new Error('Aucun compte élève accessible dans cette connexion.');
  let lastError;
  let best = null;
  for (const type of ['W', 'E']) {
    const response = await api.fetchCloud(account.id, { type, profondeur: 100 });
    if (response?.code === 200 && response.data) {
      const candidate = rootNode(response.data);
      if (candidate) {
        const score = nodeCount(candidate);
        if (!best || score > best.score) best = { type, root: candidate, score };
      }
    }
    lastError = response?.message || `code ${response?.code ?? 'inconnu'}`;
  }
  if (best) {
    cloudRoot = best.root;
    cloudType = best.type;
    cloudId = account.id;
    lastTreeLoad = Date.now();
    console.log(`Cloud ÉcoleDirecte chargé (type ${cloudType}, ${best.score} éléments).`);
    return;
  }
  throw new Error(`Impossible de charger le Cloud : ${lastError || 'réponse vide'}.`);
}
async function refreshTree() {
  if (Date.now() - lastTreeLoad < 15000) return;
  const response = await api.fetchCloud(cloudId, { type: cloudType, profondeur: 100 });
  if (response?.code !== 200 || !response.data) throw new Error(`Actualisation Cloud refusée (code ${response?.code ?? 'inconnu'}).`);
  cloudRoot = rootNode(response.data);
  lastTreeLoad = Date.now();
}
function send(res, status, body = '', headers = {}) {
  res.writeHead(status, { 'Content-Length': Buffer.byteLength(body), ...headers });
  res.end(body);
}
const server = http.createServer(async (req, res) => {
  try {
    const requestPath = new URL(req.url, `http://${HOST}:${PORT}`).pathname;
    await refreshTree();
    if (req.method === 'OPTIONS') return send(res, 200, '', { DAV: '1', Allow: 'OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE' });
    if (req.method === 'PROPFIND') {
      const node = lookup(requestPath);
      if (!node) return send(res, 404);
      const depthHeader = String(req.headers.depth || '1').toLowerCase();
      const depth = depthHeader === '0' ? 0 : depthHeader === 'infinity' ? -1 : 1;
      const responses = [];
      walk(node, segments(requestPath), depth, responses);
      const body = `<?xml version="1.0" encoding="utf-8"?><d:multistatus xmlns:d="DAV:">${responses.join('')}</d:multistatus>`;
      return send(res, 207, body, { 'Content-Type': 'application/xml; charset=utf-8', DAV: '1' });
    }
    if (req.method === 'GET' || req.method === 'HEAD') {
      const node = lookup(requestPath);
      if (!node) return send(res, 404);
      if (isFolder(node)) return send(res, 405);
      if (!node.id) return send(res, 404);
      if (req.method === 'HEAD') return send(res, 200, '', { 'Content-Type': mimeType(nodeName(node)), 'Content-Length': Number(node.taille ?? node.size ?? 0) });
      const file = await api.downloadFile(node.id, { type: 'CLOUD' });
      res.writeHead(200, { 'Content-Type': mimeType(nodeName(node)), 'Content-Length': file.buffer.length, 'Content-Disposition': `inline; filename*=UTF-8''${encodeURIComponent(nodeName(node))}` });
      return res.end(file.buffer);
    }
    if (req.method === 'PUT') {
      const { name, parent } = parentFor(requestPath);
      if (!name || !parent || !isFolder(parent) || !parent.id) return send(res, 409, 'Dossier de destination invalide.');
      const result = await api.uploadCloudFile(parent.id, name, await readRequestBody(req));
      apiSucceeded(result);
      lastTreeLoad = 0;
      await refreshTree();
      return send(res, 201);
    }
    if (req.method === 'MKCOL') {
      const { name, parent } = parentFor(requestPath);
      if (!name || !parent || !isFolder(parent) || !parent.id) return send(res, 409, 'Dossier parent invalide.');
      if (childrenOf(parent).some(child => nodeName(child) === name)) return send(res, 405, 'Un élément de ce nom existe déjà.');
      const result = await api.cloudMutation(cloudId, {
        type: cloudType,
        verb: 'post',
        payload: { parentNode: { id: parent.id }, libelle: name, typeRessource: 'folder' }
      });
      apiSucceeded(result);
      lastTreeLoad = 0;
      await refreshTree();
      return send(res, 201);
    }
    if (req.method === 'DELETE') {
      const node = lookup(requestPath);
      if (!node || !node.id) return send(res, 404);
      const result = await api.cloudMutation(cloudId, {
        type: cloudType,
        verb: 'delete',
        payload: { tabNodes: [node] }
      });
      apiSucceeded(result);
      lastTreeLoad = 0;
      await refreshTree();
      return send(res, 204);
    }
    if (['MOVE', 'COPY', 'LOCK', 'UNLOCK'].includes(req.method)) return send(res, 405, 'Cette opération WebDAV n’est pas disponible.');
    return send(res, 405);
  } catch (error) {
    console.error(`[${req.method} ${req.url}] ${error.message}`);
    return send(res, 502, 'Erreur de connexion au Cloud ÉcoleDirecte.');
  }
});
await loginAndFindCloud();
server.listen(PORT, HOST, () => {
  console.log(`Pont WebDAV local prêt : http://${HOST}:${PORT}/`);
  console.log('Lecture, envoi, création de dossiers et suppression activés.');
  console.log('Attention : une suppression est immédiate dans ÉcoleDirecte.');
  console.log('Arrêt : Ctrl+C.');
});
