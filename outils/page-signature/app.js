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
let signature = null;   // contenu de signature-editeur.json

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

async function loadReleases() {
  const box = $("releases");
  try {
    const r = await fetch(API + "/releases?per_page=8", { headers: { Accept: "application/vnd.github+json" } });
    if (!r.ok) throw new Error("GitHub a répondu " + r.status);
    const list = await r.json();
    box.textContent = "";
    for (const rel of list) {
      const signed = (rel.assets || []).some((a) => a.name === "signature-editeur.json");
      const marker = MARKER.exec(rel.body || "");
      const b = el("button", rel.tag_name + (signed ? " — signée" : marker ? " — à signer" : " — manifeste absent"), "release" + (signed ? " done" : ""));
      b.disabled = !marker;
      b.onclick = () => select(rel.tag_name, marker[1], signed);
      box.append(b);
    }
    if (!list.length) box.append(el("p", "Aucune version publiée.", "muted"));
  } catch (e) {
    box.textContent = "Impossible de lire les versions : " + e.message;
  }
}

function select(tag, base64, signed) {
  const raw = fromB64(base64);
  let manifest;
  try { manifest = JSON.parse(new TextDecoder().decode(raw)); } catch (e) { return alertBox("Manifeste illisible dans les notes de " + tag + "."); }
  if ("v" + manifest.version !== tag || manifest.product !== "algosafe" || manifest.format !== 1)
    return alertBox("Le manifeste ne correspond pas à " + tag + " : ne signez pas.");
  current = { tag, raw, manifest };
  signature = null;
  $("result").hidden = true;
  $("d-title").textContent = "Algosafe " + manifest.version;
  $("d-state").textContent = (signed ? "Déjà signée (une nouvelle signature remplacera l'ancienne). " : "") + "Produite par la CI le " + new Date(manifest.timestamp).toLocaleString("fr-FR") + ".";
  const body = $("d-files");
  body.textContent = "";
  for (const f of manifest.files) {
    const tr = el("tr");
    let sha;
    try { sha = hex(fromB64(f.sha256)).slice(0, 16) + "…"; } catch (e) { sha = "illisible"; }
    tr.append(el("td", f.name), el("td", (f.size / 1048576).toFixed(1) + " Mo"), el("td", sha, "mono"));
    body.append(tr);
  }
  $("detail").hidden = false;
  $("detail").scrollIntoView({ behavior: "smooth" });
}

async function sign() {
  if (!current) return;
  const allow = pinned.concat(localKeys());
  if (!allow.length) return alertBox("Aucune clé enregistrée : enregistrez d'abord votre clé de sécurité.");
  const data = new Uint8Array(DOMAIN.length + current.raw.length);
  data.set(DOMAIN); data.set(current.raw, DOMAIN.length);
  try {
    const cred = await navigator.credentials.get({ publicKey: {
      challenge: await sha256(data),
      rpId: location.hostname,
      allowCredentials: allow.map((k) => ({ type: "public-key", id: fromB64u(k.credentialId) })),
      userVerification: "required",
      timeout: 120000,
    } });
    const id = b64u(cred.rawId);
    signature = JSON.stringify({
      format: 1,
      version: current.manifest.version,
      credentialId: id,
      authenticatorData: b64u(cred.response.authenticatorData),
      clientDataJSON: b64u(cred.response.clientDataJSON),
      signature: b64u(cred.response.signature),
    }, null, 2);
    const key = allow.find((k) => k.credentialId === id);
    const isPinned = pinned.some((k) => k.credentialId === id);
    $("r-msg").textContent = "Version " + current.manifest.version + " signée avec « " + (key ? key.name : "clé inconnue") + " »."
      + (isPinned ? "" : " Attention : cette clé n'est pas encore épinglée dans l'agent, la signature sera refusée.");
    $("btn-send").disabled = !get("algosafe-jeton");
    $("result").hidden = false;
  } catch (e) {
    alertBox("Signature annulée ou refusée : " + e.message);
  }
}

async function send() {
  const token = get("algosafe-jeton");
  if (!token || !signature) return;
  $("btn-send").disabled = true;
  try {
    const r = await fetch(API + "/actions/workflows/" + WORKFLOW + "/dispatches", {
      method: "POST",
      headers: { Accept: "application/vnd.github+json", Authorization: "Bearer " + token, "X-GitHub-Api-Version": "2022-11-28" },
      body: JSON.stringify({ ref: "main", inputs: { tag: current.tag, signature } }),
    });
    if (r.status !== 204) throw new Error("GitHub a répondu " + r.status + " " + (await r.text()).slice(0, 200));
    $("r-msg").textContent = "Envoyée. GitHub vérifie la signature et la joint à " + current.tag + " (environ une minute).";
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
  a.href = URL.createObjectURL(new Blob([signature], { type: "application/json" }));
  a.download = "signature-editeur.json";
  a.click();
}

// ---------- Demandes de licence (format : src/Algosafe.Core/Licensing/LicenceRequest.cs) ----------

const REQ_BEGIN = "-----DEBUT DEMANDE DE LICENCE ALGOSAFE-----";
const REQ_END = "-----FIN DEMANDE DE LICENCE ALGOSAFE-----";
const STATUS = { particulier: "Particulier", entreprise: "Entreprise", "organisme-public": "Organisme public", association: "Association ou ONG", autre: "Autre" };
const STATE = { new: "À traiter", accepted: "Acceptée", refused: "Refusée" };
let answering = null;   // demande acceptée en cours de signature

function requests() { try { return JSON.parse(localStorage.getItem("algosafe-demandes") || "[]"); } catch (e) { return []; } }
function saveRequests(list) { try { localStorage.setItem("algosafe-demandes", JSON.stringify(list)); } catch (e) { alertBox("Impossible d'enregistrer la liste dans ce navigateur : " + e.message); } }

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
    if (r.type !== "algosafe-demande-licence" || r.format !== 1) throw new Error("ce n'est pas une demande de licence Algosafe");
    if (!r.id || !r.licensee || !r.email) throw new Error("demande incomplète");
    found.push(r);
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

function setState(id, state, extra) {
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
  $("lic-seats").value = String(r.seats || 0);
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
    card.append(el("p", (STATUS[r.status] || r.status) + " · " + r.seats + " poste(s) · " + [r.windows ? "Windows" : "", r.android ? "Android" : ""].filter(Boolean).join(" + ")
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
    let added = 0;
    for (const item of incoming) {
      if (!item?.request?.id || item.request.type !== "algosafe-demande-licence") continue;
      if (list.some((x) => x.request.id === item.request.id)) continue;
      list.push({ request: item.request, state: STATE[item.state] ? item.state : "new", received: item.received || null, decided: item.decided || null, licenceId: item.licenceId || null });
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
  const seats = Math.max(0, parseInt($("lic-seats").value || "0", 10) || 0);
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
    expires: $("lic-end").value || null,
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
      + (answering ? " Demande passée en « Acceptée » : envoyez la licence depuis la liste des demandes." : "");
    if (answering) {
      setState(answering, "accepted", { licenceId: terms.id });
      answering = null;
      $("lic-from").hidden = true;
    }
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
