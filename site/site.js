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

  // Licence request: prepares an email in the visitor's mail app (mailto), nothing is sent by the site.
  var form = document.getElementById("licence-form");
  if (form) form.addEventListener("submit", function (ev) {
    ev.preventDefault();
    var f = form.elements, state = document.getElementById("licence-state");
    var to = form.getAttribute("data-contact");
    if (!to) { state.textContent = en ? "Requests are not open yet: please come back soon." : "Les demandes ne sont pas encore ouvertes : revenez bientôt."; return; }
    var apps = [f.windows.checked ? "Windows" : "", f.android.checked ? "Android" : ""].filter(Boolean).join(", ");
    var lines = en
      ? ["Licensee: " + f.titulaire.value, "Name: " + f.nom.value, "Email: " + f.email.value, "Seats: " + f.postes.value,
         "Applications: " + apps, "Type: " + (f.type.value === "gratuite" ? "free" : "paid"), "", f.message.value]
      : ["Titulaire : " + f.titulaire.value, "Nom : " + f.nom.value, "E-mail : " + f.email.value, "Postes : " + f.postes.value,
         "Applications : " + apps, "Type : " + f.type.value, "", f.message.value];
    location.href = "mailto:" + encodeURIComponent(to) + "?subject=" + encodeURIComponent(form.getAttribute("data-subject") + " — " + f.titulaire.value)
      + "&body=" + encodeURIComponent(lines.join("\n"));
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
