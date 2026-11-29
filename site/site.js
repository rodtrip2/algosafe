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
