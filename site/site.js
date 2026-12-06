// Shared by the French and English pages.
(function () {
  var en = document.documentElement.lang === "en";

  // Language link: remember the choice so the French pages stop redirecting (or start redirecting) to English.
  document.querySelectorAll("a[data-lang]").forEach(function (a) {
    a.addEventListener("click", function () {
      try { localStorage.setItem("algosafe-lang", a.getAttribute("data-lang")); } catch (e) {}
      if (location.hash) a.href = a.href.split("#")[0] + location.hash;
    });
  });

  function newId() {
    if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
    return "xxxxxxxx-xxxx-4xxx-8xxx-xxxxxxxxxxxx".replace(/x/g, function () { return (Math.random() * 16 | 0).toString(16); });
  }
  function requestBlock(obj) {
    var bytes = new TextEncoder().encode(JSON.stringify(obj)), bin = "";
    for (var i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
    var b64 = btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
    return ["-----DEBUT DEMANDE DE LICENCE ALGOSAFE-----"].concat(b64.match(/.{1,64}/g)).concat(["-----FIN DEMANDE DE LICENCE ALGOSAFE-----"]).join("\r\n");
  }

  // Licence request: prepares an email in the visitor's mail app (mailto), nothing is sent by the site.
  var form = document.getElementById("licence-form");
  if (form) form.addEventListener("submit", function (ev) {
    ev.preventDefault();
    var f = form.elements, state = document.getElementById("licence-state");
    var to = form.getAttribute("data-contact");
    if (!to) { state.textContent = en ? "Requests are not open yet: please come back soon." : "Les demandes ne sont pas encore ouvertes : revenez bientôt."; return; }
    if (!f.windows.checked && !f.android.checked) { state.textContent = en ? "Tick at least one application." : "Cochez au moins une application."; return; }
    // Same block as src/Algosafe.Core/Licensing/LicenceRequest.cs: the publisher pastes it into the signing page.
    var request = {
      format: 1, type: "algosafe-demande-licence", id: newId(), date: new Date().toISOString().slice(0, 10),
      licensee: f.titulaire.value.trim(), contact: f.nom.value.trim(), email: f.email.value.trim(), status: f.statut.value,
      seats: Math.max(1, parseInt(f.postes.value, 10) || 1), windows: f.windows.checked, android: f.android.checked,
      kind: f.type.value, message: f.message.value.trim(), source: en ? "site (en)" : "site"
    };
    var labels = { particulier: "Particulier", entreprise: "Entreprise", "organisme-public": "Organisme public", association: "Association ou ONG", autre: "Autre" };
    var apps = [request.windows ? "Windows" : "", request.android ? "Android" : ""].filter(Boolean).join(", ");
    var lines = ["Titulaire : " + request.licensee, "Contact : " + request.contact, "E-mail : " + request.email, "Statut : " + labels[request.status],
      "Postes et téléphones : " + request.seats, "Applications : " + apps, "Type : " + request.kind, "Envoyée depuis : " + request.source, "", request.message, "",
      "(Bloc à coller dans la page de signature, section « Demandes ». Merci de ne pas le modifier.)", requestBlock(request)];
    location.href = "mailto:" + encodeURIComponent(to) + "?subject=" + encodeURIComponent(form.getAttribute("data-subject") + " — " + request.licensee)
      + "&body=" + encodeURIComponent(lines.join("\r\n"));
    state.textContent = en ? "Your mail app should open with the request: send it from there." : "Votre messagerie doit s'ouvrir avec la demande : envoyez-la depuis là.";
  });

  // Number, date and sizes of the latest version, read from GitHub's public releases page.
  // Without an answer, the download links still work.
  if (!document.querySelector("[data-version], [data-date], [data-size]")) return;
  fetch("https://api.github.com/repos/rodtrip2/algosafe/releases/latest")
    .then(function (r) { return r.ok ? r.json() : null; })
    .then(function (rel) {
      if (!rel) return;
      document.querySelectorAll("[data-version]").forEach(function (el) { el.textContent = rel.tag_name; });
      if (rel.published_at) document.querySelectorAll("[data-date]").forEach(function (el) {
        var d = new Date(rel.published_at).toLocaleDateString(en ? "en-GB" : "fr-FR", { day: "numeric", month: "long", year: "numeric" });
        el.textContent = (en ? "published on " : "publiée le ") + d;
      });
      (rel.assets || []).forEach(function (a) {
        var el = document.querySelector('[data-size="' + a.name + '"]');
        if (el) el.textContent = Math.round(a.size / 1048576) + (en ? " MB" : " Mo");
      });
    })
    .catch(function () {});
})();
