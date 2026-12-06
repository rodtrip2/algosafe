# Page de signature des versions

Page statique (sans script tiers) servie sur `https://signature.ricart-hamon.com` par GitHub Pages, depuis un petit
dépôt public séparé qui contient seulement ces fichiers (`index.html`, `app.js`, `style.css`, `CNAME`).

- **Enregistrer une clé** : crée une clé WebAuthn ES256 (P-256) liée à `signature.ricart-hamon.com` sur la YubiKey et
  affiche sa clé publique, à ajouter dans `src/Algosafe.Agent/editeur-webauthn.json` (une principale, une de secours).
- **Signer une version** : lit les versions publiées (API GitHub publique), prend le manifeste copié par la CI dans les
  notes de la version, et demande à la YubiKey de signer `SHA-256("ALGS-mise-a-jour-webauthn-v1" ‖ 0 ‖ manifeste)` avec
  vérification de l'utilisateur (code PIN). Le résultat est `signature-editeur.json`.
- **Joindre** : avec un jeton GitHub « fine-grained » limité à `Actions : Read and write` sur ce dépôt, la page lance le
  workflow `signature-editeur.yml`, qui vérifie la signature contre les clés épinglées puis la joint à la version.
  Sans jeton, le fichier se télécharge et se joint à la main depuis la page Releases.
- **Émettre une licence** : titulaire, gratuite ou payante, nombre de postes (indicatif), date de fin, applications
  (Windows, Android). La YubiKey signe `SHA-256("ALGS-licence-webauthn-v1" ‖ 0 ‖ conditions)` ; le fichier
  `<titulaire>.algosafe-licence` se télécharge (vérifié par `src/Algosafe.Core/Licensing/Licence.cs`).
- **Demandes de licence** : coller l'e-mail reçu (bloc « DEMANDE DE LICENCE ALGOSAFE », produit par Algosafe ou par
  le site, format de `src/Algosafe.Core/Licensing/LicenceRequest.cs`). Liste gardée dans le navigateur (`localStorage`,
  export/import JSON) : à traiter, acceptée, refusée. « Accepter » préremplit « Émettre une licence » ; une fois signée,
  la demande passe en « Acceptée » et un lien prépare l'e-mail de réponse (joindre le fichier à la main).

Le format est vérifié par l'agent dans `src/Algosafe.Core/Updates/EditorSignature.cs`. Toute modification de cette page
doit être recopiée dans le dépôt de la page (même protections que ce dépôt : règles sur `main`, 2FA).
