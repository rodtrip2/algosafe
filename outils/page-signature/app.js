// Page de signature des versions Algosafe (WebAuthn). Aucun script tiers, aucune donnée envoyée ailleurs qu'à GitHub.
// Format vérifié par l'agent : src/Algosafe.Core/Updates/EditorSignature.cs.
"use strict";

const REPO = "rodtrip2/algosafe";
const API = "https://api.github.com/repos/" + REPO;
const KEYS_URL = "https://raw.githubusercontent.com/" + REPO + "/main/src/Algosafe.Agent/editeur-webauthn.json";
const WORKFLOW = "signature-editeur.yml";
const DOMAIN = new TextEncoder().encode("ALGS-mise-a-jour-webauthn-v1\0");
const LICENCE_DOMAIN = new TextEncoder().encode("ALGS-licence-webauthn-v1\0");
const MARKER = /<!-- algosafe-manifeste: ([A-Za-z0-9+/=]+) -->/;

const $ = (id) => document.getElementById(id);
const b64u = (buf) => btoa(String.fromCharCode(...new Uint8Array(buf))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
const fromB64u = (s) => { s = s.replace(/-/g, "+").replace(/_/g, "/"); while (s.length % 4) s += "="; return fromB64(s); };
const fromB64 = (s) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0));
const b64 = (buf) => btoa(String.fromCharCode(...new Uint8Array(buf)));
const hex = (buf) => [...new Uint8Array(buf)].map((b) => b.toString(16).padStart(2, "0")).join("");
const sha256 = async (bytes) => new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));

function store(kind) { try { return kind === "local" ? localStorage : sessionStorage; } catch (e) { return null; } }
function get(key) { for (const k of ["session", "local"]) { try { const v = store(k)?.getItem(key); if (v) return v; } catch (e) {} } return null; }
function set(key, value, remember) {
  for (const k of ["session", "local"]) { try { store(k)?.removeItem(key); } catch (e) {} }
  if (value) try { store(remember ? "local" : "session")?.setItem(key, value); } catch (e) {}
}
function el(tag, text, cls) { const e = document.createElement(tag); if (text != null) e.textContent = text; if (cls) e.className = cls; return e; }

let pinned = [];        // clés épinglées dans l'agent (dépôt, branche main)
let current = null;     // { tag, raw (octets du manifeste), manifest }
let signature = null;   // { tag, json (contenu de signature-editeur.json) }
let selection = 0;      // numéro du dernier choix : une vérification dépassée par un autre choix est ignorée

// ---------- Clés ----------

function localKeys() { try { return JSON.parse(get("algosafe-cles") || "[]"); } catch (e) { return []; } }

async function loadPinned() {
  const box = $("pinned");
  try {
    const r = await fetch(KEYS_URL, { cache: "no-store" });
    const data = await r.json();
    if (data.rpId !== location.hostname) box.prepend(el("p", "Attention : cette page n'est pas celle épinglée dans l'agent (" + data.rpId + "). Les signatures faites ici seront refusées.", "warn"));
    pinned = data.keys || [];
    box.querySelectorAll("p.muted").forEach((p) => p.remove());
    if (!pinned.length) box.append(el("p", "Aucune clé épinglée pour l'instant : enregistrez vos deux clés ci-dessus, puis envoyez les blocs à Claude.", "muted"));
    for (const k of pinned) {
      const fp = hex(await sha256(fromB64(k.publicKey)));
      box.append(el("p", k.name + " — " + fp.match(/.{4}/g).slice(0, 8).join(" ") + "…"));
    }
  } catch (e) {
    box.textContent = "Impossible de lire les clés épinglées : " + e.message;
  }
}

async function register() {
  if (!window.PublicKeyCredential) return alertBox("Ce navigateur ne gère pas les clés de sécurité (WebAuthn).");
  const name = $("reg-name").value.trim() || "Clé de sécurité";
  try {
    const cred = await navigator.credentials.create({ publicKey: {
      rp: { id: location.hostname, name: "Signature Algosafe" },
      user: { id: crypto.getRandomValues(new Uint8Array(16)), name: "editeur-algosafe", displayName: "Éditeur Algosafe" },
      challenge: crypto.getRandomValues(new Uint8Array(32)),
      pubKeyCredParams: [{ type: "public-key", alg: -7 }], // ES256 (P-256) uniquement
      authenticatorSelection: { authenticatorAttachment: "cross-platform", residentKey: "discouraged", userVerification: "required" },
      attestation: "none",
      timeout: 120000,
      excludeCredentials: pinned.concat(localKeys()).map((k) => ({ type: "public-key", id: fromB64u(k.credentialId) })),
    } });
    if (typeof cred.response.getPublicKey !== "function" || cred.response.getPublicKeyAlgorithm() !== -7)
      return alertBox("Clé publique non lisible dans ce navigateur : essayez Chrome, Edge, Brave, Firefox ou Safari récents.");
    const spki = cred.response.getPublicKey();
    const entry = { name, credentialId: b64u(cred.rawId), publicKey: b64(spki) };
    const keys = localKeys().filter((k) => k.credentialId !== entry.credentialId);
    keys.push(entry);
    set("algosafe-cles", JSON.stringify(keys), true);
    $("reg-fp").textContent = hex(await sha256(spki)).match(/.{4}/g).join(" ");
    $("reg-json").value = JSON.stringify(entry, null, 2);
    $("reg-result").hidden = false;
  } catch (e) {
    alertBox("Enregistrement annulé ou refusé : " + e.message);
  }
}

// ---------- Versions ----------

async function gh(path) {
  const headers = { Accept: "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28" };
  const token = get("algosafe-jeton");
  if (token) headers.Authorization = "Bearer " + token; // plus de requêtes permises par heure
  const r = await fetch(API + path, { headers, cache: "no-store" });
  if (!r.ok) throw new Error("GitHub a répondu " + r.status + " pour " + path);
  return r.json();
}

async function loadReleases() {
  const box = $("releases");
  try {
    const list = await gh("/releases?per_page=8");
    box.textContent = "";
    list.forEach((rel, i) => {
      const signed = (rel.assets || []).some((a) => a.name === "signature-editeur.json");
      const marker = MARKER.exec(rel.body || "");
      const b = el("button", rel.tag_name + (signed ? " — signée" : marker ? " — à signer" : " — manifeste absent"), "release" + (signed ? " done" : ""));
      b.disabled = !marker;
      b.onclick = () => select(rel, list.slice(i + 1).find((x) => !x.draft) || null, marker[1], signed);
      box.append(b);
    });
    if (!list.length) box.append(el("p", "Aucune version publiée.", "muted"));
  } catch (e) {
    box.textContent = "Impossible de lire les versions : " + e.message;
  }
}

async function select(rel, previous, base64, signed) {
  const mine = ++selection;
  // Rien n'est signable tant que cette version-ci n'est pas vérifiée, même si l'affichage s'arrête sur une erreur.
  current = null;
  signature = null;
  $("btn-sign").disabled = true;
  $("detail").hidden = true;
  $("result").hidden = true;
  const tag = rel.tag_name;
  const raw = fromB64(base64);
  let manifest;
  try { manifest = JSON.parse(new TextDecoder().decode(raw)); } catch (e) { return alertBox("Manifeste illisible dans les notes de " + tag + "."); }
  if ("v" + manifest.version !== tag || manifest.product !== "algosafe" || manifest.format !== 1)
    return alertBox("Le manifeste ne correspond pas à " + tag + " : ne signez pas.");
  if (!Array.isArray(manifest.files) || !manifest.files.length) return alertBox("Le manifeste de " + tag + " ne liste aucun fichier : ne signez pas.");
  $("d-title").textContent = "Algosafe " + manifest.version;
  $("d-state").textContent = (signed ? "Déjà signée (une nouvelle signature remplacera l'ancienne). " : "") + "Produite par la CI le " + new Date(manifest.timestamp).toLocaleString("fr-FR") + ".";
  const body = $("d-files");
  body.textContent = "";
  for (const f of manifest.files) {
    const tr = el("tr");
    let sha;
    try { sha = hex(fromB64(f.sha256)).match(/.{8}/g).join(" "); } catch (e) { sha = "illisible"; }
    tr.append(el("td", f.name), el("td", (f.size / 1048576).toFixed(1) + " Mo"), el("td", sha, "mono"));
    body.append(tr);
  }
  $("d-checks").replaceChildren(el("li", "Vérification de l'origine de la version…", "muted"));
  $("d-commits").replaceChildren();
  $("detail").hidden = false;
  $("detail").scrollIntoView({ behavior: "smooth" });

  let checks;
  try { checks = await provenance(rel, raw, manifest); }
  catch (e) { checks = [{ ok: false, text: "Vérification impossible : " + e.message }]; }
  if (mine !== selection) return; // une autre version a été choisie entre-temps
  const list = $("d-checks");
  list.replaceChildren();
  for (const c of checks) list.append(el("li", (c.ok ? "✓ " : "✗ ") + c.text, c.ok ? "ok" : "bad"));
  const allOk = checks.every((c) => c.ok);
  if (allOk) current = { tag, raw, manifest };
  else list.append(el("li", "Ne signez pas : une vérification a échoué. Relancez la publication depuis main, ou demandez de l'aide.", "warn"));
  $("btn-sign").disabled = !allOk;
  await showCommits(previous, tag, checks.commit, mine);
}

/**
 * Preuves que le manifeste des notes est bien celui que la CI a produit depuis main, avant de le signer :
 * mêmes octets que le manifeste.json joint par la CI, mêmes empreintes que les exécutables joints (empreintes
 * calculées par GitHub), étiquette pointant sur un commit signé de main, CI de l'étiquette réussie et fichiers
 * joints pendant cette exécution. Les notes et les fichiers joints ne sont lisibles que par l'API (pas de CORS).
 */
async function provenance(rel, raw, manifest) {
  const checks = [];
  const add = (ok, text) => { checks.push({ ok: !!ok, text }); return ok; };
  const BOT = "github-actions[bot]";
  const assets = rel.assets || [];
  const digestOf = (a) => (a && /^sha256:[0-9a-f]{64}$/.test(a.digest || "") ? a.digest.slice(7) : null);

  const m = assets.find((a) => a.name === "manifeste.json");
  add(m && m.uploader?.login === BOT && digestOf(m) === hex(await sha256(raw)),
    "Le manifeste affiché est octet pour octet le manifeste.json joint par la CI.");
  for (const f of manifest.files) {
    const a = assets.find((x) => x.name === f.name);
    let expected = null;
    try { expected = hex(fromB64(f.sha256)); } catch (e) {}
    add(a && a.uploader?.login === BOT && a.size === f.size && expected && digestOf(a) === expected,
      f.name + " : fichier joint par la CI, même taille et même empreinte SHA-256 (calculée par GitHub).");
  }

  const ref = await gh("/git/ref/tags/" + encodeURIComponent(rel.tag_name));
  let sha = ref.object.sha;
  if (ref.object.type === "tag") sha = (await gh("/git/tags/" + sha)).object.sha;
  checks.commit = sha;
  const cmp = await gh("/compare/main..." + sha);
  add(cmp.status === "identical" || cmp.status === "behind", "L'étiquette " + rel.tag_name + " désigne un commit de main (" + sha.slice(0, 12) + ").");
  const commit = await gh("/commits/" + sha);
  add(commit.commit?.verification?.verified === true, "Ce commit porte une signature reconnue par GitHub.");

  const runs = await gh("/actions/workflows/ci.yml/runs?event=push&head_sha=" + sha + "&per_page=20");
  const run = (runs.workflow_runs || []).find((r) => r.head_branch === rel.tag_name && r.path === ".github/workflows/ci.yml" && r.conclusion === "success");
  const inRun = (a) => run && a && new Date(a.updated_at) >= new Date(run.created_at) && new Date(a.updated_at) <= new Date(new Date(run.updated_at).getTime() + 60000);
  add(run && [m, ...manifest.files.map((f) => assets.find((x) => x.name === f.name))].every(inRun),
    "Les fichiers ont été joints pendant l'exécution réussie de la CI sur l'étiquette" + (run ? " (exécution " + run.id + ")." : "."));
  return checks;
}

/** Ce qui entre dans la version : la liste des commits depuis la version précédente. */
async function showCommits(previous, tag, sha, mine) {
  const box = $("d-commits");
  if (!previous) { box.append(el("p", "Première version : pas de version précédente à comparer.", "muted small")); return; }
  try {
    const cmp = await gh("/compare/" + encodeURIComponent(previous.tag_name) + "..." + (sha || encodeURIComponent(tag)));
    if (mine !== selection) return;
    box.append(el("p", cmp.total_commits + " commit(s) depuis " + previous.tag_name + " :", "small"));
    const ul = el("ul", null, "small");
    for (const c of (cmp.commits || []).slice(-30).reverse())
      ul.append(el("li", c.sha.slice(0, 7) + " " + c.commit.message.split("\n")[0] + (c.commit.verification?.verified ? "" : " (non signé)")));
    box.append(ul);
    const a = el("a", "Voir toutes les modifications sur GitHub");
    a.href = "https://github.com/" + REPO + "/compare/" + encodeURIComponent(previous.tag_name) + "..." + encodeURIComponent(tag);
    a.rel = "noreferrer";
    box.append(a);
  } catch (e) {
    if (mine === selection) box.append(el("p", "Liste des modifications illisible : " + e.message, "muted small"));
  }
}

async function sign() {
  const version = current; // ce qui est affiché au moment du clic, jusqu'à la fin de la signature
  if (!version) return;
  const allow = pinned.concat(localKeys());
  if (!allow.length) return alertBox("Aucune clé enregistrée : enregistrez d'abord votre clé de sécurité.");
  const data = new Uint8Array(DOMAIN.length + version.raw.length);
  data.set(DOMAIN); data.set(version.raw, DOMAIN.length);
  try {
    const cred = await navigator.credentials.get({ publicKey: {
      challenge: await sha256(data),
      rpId: location.hostname,
      allowCredentials: allow.map((k) => ({ type: "public-key", id: fromB64u(k.credentialId) })),
      userVerification: "required",
      timeout: 120000,
    } });
    if (version !== current) return alertBox("Une autre version a été choisie pendant la signature : recommencez.");
    const id = b64u(cred.rawId);
    signature = { tag: version.tag, json: JSON.stringify({
      format: 1,
      version: version.manifest.version,
      credentialId: id,
      authenticatorData: b64u(cred.response.authenticatorData),
      clientDataJSON: b64u(cred.response.clientDataJSON),
      signature: b64u(cred.response.signature),
    }, null, 2) };
    const key = allow.find((k) => k.credentialId === id);
    const isPinned = pinned.some((k) => k.credentialId === id);
    $("r-msg").textContent = "Version " + version.manifest.version + " signée avec « " + (key ? key.name : "clé inconnue") + " »."
      + (isPinned ? "" : " Attention : cette clé n'est pas encore épinglée dans l'agent, la signature sera refusée.");
    $("btn-send").disabled = !get("algosafe-jeton");
    $("result").hidden = false;
  } catch (e) {
    alertBox("Signature annulée ou refusée : " + e.message);
  }
}

async function send() {
  const token = get("algosafe-jeton");
  const signed = signature;
  if (!token || !signed) return;
  $("btn-send").disabled = true;
  try {
    const r = await fetch(API + "/actions/workflows/" + WORKFLOW + "/dispatches", {
      method: "POST",
      headers: { Accept: "application/vnd.github+json", Authorization: "Bearer " + token, "X-GitHub-Api-Version": "2022-11-28" },
      body: JSON.stringify({ ref: "main", inputs: { tag: signed.tag, signature: signed.json } }),
    });
    if (r.status !== 204) throw new Error("GitHub a répondu " + r.status + " " + (await r.text()).slice(0, 200));
    if (signed !== signature) return alertBox("Signature de " + signed.tag + " envoyée.");
    $("r-msg").textContent = "Envoyée. GitHub vérifie la signature et la joint à " + signed.tag + " (environ une minute).";
    const a = el("a", "Suivre la vérification sur GitHub");
    a.href = "https://github.com/" + REPO + "/actions/workflows/" + WORKFLOW;
    a.rel = "noreferrer";
    $("r-msg").append(" ", a);
  } catch (e) {
    $("btn-send").disabled = false;
    alertBox("Envoi impossible : " + e.message);
  }
}

function download() {
  if (!signature) return;
  const a = el("a");
  a.href = URL.createObjectURL(new Blob([signature.json], { type: "application/json" }));
  a.download = "signature-editeur.json";
  a.click();
}

// ---------- Demandes de licence (format : src/Algosafe.Core/Licensing/LicenceRequest.cs) ----------

const REQ_BEGIN = "-----DEBUT DEMANDE DE LICENCE ALGOSAFE-----";
const REQ_END = "-----FIN DEMANDE DE LICENCE ALGOSAFE-----";
const STATUS = { particulier: "Particulier", entreprise: "Entreprise", "organisme-public": "Organisme public", association: "Association ou ONG", autre: "Autre" };
const STATE = { new: "À traiter", accepted: "Acceptée", refused: "Refusée" };
let answering = null;   // demande acceptée en cours de signature

function requests() {
  try {
    const list = JSON.parse(localStorage.getItem("algosafe-demandes") || "[]");
    return Array.isArray(list) ? list.filter((x) => x?.request?.id) : [];
  } catch (e) { return []; }
}
function saveRequests(list) { try { localStorage.setItem("algosafe-demandes", JSON.stringify(list)); } catch (e) { alertBox("Impossible d'enregistrer la liste dans ce navigateur : " + e.message); } }

/** Demande reçue ramenée aux champs attendus, du bon type : elle vient d'un e-mail, n'importe qui peut l'écrire. */
function cleanRequest(r) {
  if (r?.type !== "algosafe-demande-licence" || r.format !== 1) throw new Error("ce n'est pas une demande de licence Algosafe");
  const text = (v, max) => (typeof v === "string" ? v.trim().slice(0, max) : "");
  const c = {
    type: r.type, format: 1, id: text(r.id, 80), date: text(r.date, 10), licensee: text(r.licensee, 120), contact: text(r.contact, 120),
    email: text(r.email, 200), status: text(r.status, 40), seats: Number.isSafeInteger(r.seats) && r.seats > 0 ? r.seats : null,
    windows: r.windows === true, android: r.android === true, kind: r.kind === "payante" ? "payante" : "gratuite",
    message: text(r.message, 4000), source: text(r.source, 120),
  };
  if (!c.id || !c.licensee || !c.email) throw new Error("demande incomplète");
  return c;
}

/** Toutes les demandes trouvées dans un texte collé (plusieurs e-mails possibles). */
function parseRequests(text) {
  const found = [];
  let at = 0;
  for (;;) {
    const start = text.indexOf(REQ_BEGIN, at);
    if (start < 0) break;
    const stop = text.indexOf(REQ_END, start + REQ_BEGIN.length);
    if (stop < 0) break;
    at = stop + REQ_END.length;
    const b = text.slice(start + REQ_BEGIN.length, stop).replace(/[^A-Za-z0-9_-]/g, "");
    let r;
    try { r = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(fromB64u(b))); }
    catch (e) { throw new Error("bloc illisible (abîmé par la messagerie ?)"); }
    found.push(cleanRequest(r));
  }
  if (!found.length) throw new Error("aucun bloc « DEMANDE DE LICENCE ALGOSAFE » dans le texte");
  return found;
}

function addRequests() {
  let found;
  try { found = parseRequests($("req-paste").value); } catch (e) { return alertBox("Demande refusée : " + e.message); }
  const list = requests();
  let added = 0;
  for (const r of found) {
    if (list.some((x) => x.request.id === r.id)) continue;
    list.unshift({ request: r, state: "new", received: new Date().toISOString().slice(0, 10) });
    added++;
  }
  saveRequests(list);
  $("req-paste").value = "";
  $("req-msg").textContent = added ? added + " demande(s) ajoutée(s)." : "Déjà dans la liste.";
  showRequests();
}

/** La licence en préparation ne répond plus à cette demande (refusée, supprimée, remise à traiter). */
function stopAnswering(id) {
  if (answering !== id) return;
  answering = null;
  $("lic-from").hidden = true;
}

function setState(id, state, extra) {
  stopAnswering(id);
  const list = requests();
  const item = list.find((x) => x.request.id === id);
  if (!item) return;
  Object.assign(item, { state, decided: state === "new" ? null : new Date().toISOString().slice(0, 10) }, extra || {});
  saveRequests(list);
  showRequests();
}

function mailto(r, subject, body) {
  return "mailto:" + encodeURIComponent(r.email) + "?subject=" + encodeURIComponent(subject) + "&body=" + encodeURIComponent(body.join("\r\n"));
}

function replyLink(r, text, subject, body) {
  const a = el("a", text, "button");
  a.href = mailto(r, subject, body);
  return a;
}

function accept(item) {
  const r = item.request;
  answering = r.id;
  $("lic-name").value = r.licensee;
  $("lic-kind").value = r.kind === "payante" ? "payante" : "gratuite";
  $("lic-seats").value = r.seats ? String(r.seats) : "";
  $("lic-end").value = "";
  $("lic-windows").checked = !!r.windows;
  $("lic-android").checked = !!r.android;
  $("lic-note").value = (STATUS[r.status] || r.status) + " — demande du " + r.date;
  const from = $("lic-from");
  from.hidden = false;
  from.textContent = "Préremplie depuis la demande de " + r.licensee + " (" + r.email + "). Vérifiez, puis signez : la demande passera en « Acceptée ».";
  $("licence").scrollIntoView({ behavior: "smooth" });
}

function showRequests() {
  const box = $("req-list");
  box.replaceChildren();
  const all = $("req-all").checked;
  const list = requests().filter((x) => all || x.state === "new");
  if (!list.length) { box.append(el("p", all ? "Aucune demande." : "Aucune demande à traiter.", "muted")); return; }
  for (const item of list) {
    const r = item.request;
    const card = el("div", null, "request " + item.state);
    card.append(el("h3", r.licensee + " — " + (STATE[item.state] || item.state) + (item.decided ? " le " + item.decided : "")));
    card.append(el("p", (STATUS[r.status] || r.status) + " · " + (r.seats || "nombre inconnu de") + " poste(s) · " + [r.windows ? "Windows" : "", r.android ? "Android" : ""].filter(Boolean).join(" + ")
      + " · licence " + r.kind + " demandée"));
    card.append(el("p", (r.contact ? r.contact + " · " : "") + r.email, "small"));
    card.append(el("p", "Demande du " + r.date + " (" + (r.source || "?") + ")" + (item.licenceId ? " · licence " + item.licenceId.slice(0, 8) : ""), "muted small"));
    if (r.message) card.append(el("p", r.message, "message"));
    const b = (text, fn, cls) => { const x = el("button", text, cls); x.onclick = fn; card.append(x); };
    if (item.state === "new") {
      b("Accepter et préparer la licence", () => accept(item), "primary");
      b("Refuser", () => setState(r.id, "refused"));
    } else {
      b("Remettre à traiter", () => setState(r.id, "new"));
    }
    if (item.state === "refused")
      card.append(replyLink(r, "Répondre (refus)", "Votre demande de licence Algosafe",
        ["Bonjour,", "", "Je ne peux pas donner suite à votre demande de licence Algosafe pour « " + r.licensee + " ».", "", "Cordialement,"]));
    if (item.state === "accepted")
      card.append(replyLink(r, "Envoyer la licence par e-mail", "Votre licence Algosafe",
        ["Bonjour,", "", "Voici votre licence Algosafe pour « " + r.licensee + " » (fichier joint, .algosafe-licence).",
         "Dans Algosafe : Réglages, Général, Licence, « Ajouter une licence… ». Pour tout un établissement, posez le fichier à la racine du partage.",
         "", "Cordialement,", "", "(Pensez à joindre le fichier téléchargé depuis la page de signature.)"]));
    b("Supprimer", () => {
      if (!confirmDelete(card)) return;
      stopAnswering(r.id);
      saveRequests(requests().filter((x) => x.request.id !== r.id));
      showRequests();
    });
    box.append(card);
  }
}

// Pas de boîte de dialogue du navigateur : un second clic confirme.
function confirmDelete(card) {
  if (card.dataset.confirm) return true;
  card.dataset.confirm = "1";
  card.append(el("p", "Cliquez de nouveau sur « Supprimer » pour confirmer.", "warn small"));
  return false;
}

function exportRequests() {
  const a = el("a");
  a.href = URL.createObjectURL(new Blob([JSON.stringify(requests(), null, 2)], { type: "application/json" }));
  a.download = "demandes-licence-" + new Date().toISOString().slice(0, 10) + ".json";
  a.click();
}

async function importRequests(ev) {
  const f = ev.target.files[0];
  ev.target.value = "";
  if (!f) return;
  try {
    const incoming = JSON.parse(await f.text());
    if (!Array.isArray(incoming)) throw new Error("fichier inattendu");
    const list = requests();
    const text = (v) => (typeof v === "string" ? v.slice(0, 80) : null);
    let added = 0;
    for (const item of incoming) {
      let request;
      try { request = cleanRequest(item?.request); } catch (e) { continue; }
      if (list.some((x) => x.request.id === request.id)) continue;
      list.push({ request, state: Object.hasOwn(STATE, item.state) ? item.state : "new", received: text(item.received), decided: text(item.decided), licenceId: text(item.licenceId) });
      added++;
    }
    saveRequests(list);
    $("req-msg").textContent = added + " demande(s) importée(s).";
    showRequests();
  } catch (e) {
    alertBox("Import impossible : " + e.message);
  }
}

// ---------- Licences (format vérifié par src/Algosafe.Core/Licensing/Licence.cs) ----------

async function issueLicence() {
  const licensee = $("lic-name").value.trim();
  if (!licensee) return alertBox("Indiquez le titulaire de la licence.");
  const apps = [];
  if ($("lic-windows").checked) apps.push("windows");
  if ($("lic-android").checked) apps.push("android");
  if (!apps.length) return alertBox("Cochez au moins une application.");
  // Zéro veut dire « sans limite » : une case vide ou mal remplie ne doit pas le donner sans le dire.
  const typed = $("lic-seats").value.trim();
  if (!/^\d{1,6}$/.test(typed)) return alertBox("Indiquez le nombre de postes (un nombre entier ; 0 = sans limite).");
  const seats = Number(typed);
  const end = $("lic-end");
  if (end.validity?.badInput) return alertBox("Date de fin incomplète.");
  if (end.value && end.value < new Date().toISOString().slice(0, 10)) return alertBox("La date de fin est déjà passée.");
  const request = answering;
  const allow = pinned.concat(localKeys());
  if (!allow.length) return alertBox("Aucune clé enregistrée : enregistrez d'abord votre clé de sécurité.");
  const terms = {
    format: 1,
    product: "algosafe",
    id: crypto.randomUUID(),
    licensee,
    kind: $("lic-kind").value,
    seats,
    issued: new Date().toISOString().slice(0, 10),
    expires: end.value || null,
    apps,
    note: $("lic-note").value.trim(),
  };
  const raw = new TextEncoder().encode(JSON.stringify(terms));
  const data = new Uint8Array(LICENCE_DOMAIN.length + raw.length);
  data.set(LICENCE_DOMAIN); data.set(raw, LICENCE_DOMAIN.length);
  try {
    const cred = await navigator.credentials.get({ publicKey: {
      challenge: await sha256(data),
      rpId: location.hostname,
      allowCredentials: allow.map((k) => ({ type: "public-key", id: fromB64u(k.credentialId) })),
      userVerification: "required",
      timeout: 120000,
    } });
    const id = b64u(cred.rawId);
    const file = JSON.stringify({
      format: 1,
      licence: b64u(raw),
      credentialId: id,
      authenticatorData: b64u(cred.response.authenticatorData),
      clientDataJSON: b64u(cred.response.clientDataJSON),
      signature: b64u(cred.response.signature),
    }, null, 2);
    const a = el("a");
    a.href = URL.createObjectURL(new Blob([file], { type: "application/json" }));
    a.download = licensee.replace(/[^\p{L}\p{N}_-]+/gu, "-").slice(0, 60) + ".algosafe-licence";
    a.click();
    const isPinned = pinned.some((k) => k.credentialId === id);
    $("lic-msg").textContent = "Licence signée et téléchargée (" + terms.kind + ", " + (seats ? seats + " poste(s)" : "postes sans limite") + ", "
      + (terms.expires ? "jusqu'au " + terms.expires : "sans fin") + ")."
      + (isPinned ? "" : " Attention : cette clé n'est pas encore épinglée, la licence sera refusée.")
      + (request ? " Demande passée en « Acceptée » : envoyez la licence depuis la liste des demandes." : "");
    if (request) setState(request, "accepted", { licenceId: terms.id });
  } catch (e) {
    alertBox("Signature annulée ou refusée : " + e.message);
  }
}

// ---------- Jeton ----------

function showToken() {
  const t = get("algosafe-jeton");
  $("token-state").textContent = t ? "Jeton enregistré" + (store("local")?.getItem("algosafe-jeton") ? " sur cet appareil." : " pour cet onglet.") : "Aucun jeton : la signature sera à joindre à la main.";
}

function alertBox(msg) {
  const p = el("p", msg, "warn");
  document.querySelector("main").prepend(p);
  p.scrollIntoView({ behavior: "smooth" });
  setTimeout(() => p.remove(), 15000);
}

$("btn-register").onclick = register;
$("btn-sign").onclick = sign;
$("btn-licence").onclick = issueLicence;
$("btn-req-add").onclick = addRequests;
$("req-all").onchange = showRequests;
$("btn-req-export").onclick = exportRequests;
$("req-import").onchange = importRequests;
$("btn-send").onclick = send;
$("btn-download").onclick = download;
$("btn-copy").onclick = () => navigator.clipboard.writeText($("reg-json").value);
$("btn-token").onclick = () => { set("algosafe-jeton", $("token").value.trim(), $("remember").checked); $("token").value = ""; showToken(); };
$("btn-forget").onclick = () => { set("algosafe-jeton", null); showToken(); };
showToken();
loadPinned();
loadReleases();
showRequests();
