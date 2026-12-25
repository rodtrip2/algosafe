# Essai complet Algosafe, tout en un (0.53.0) : enchaine tout ce qui se verifie sans intervention, sur un seul compte,
# avec des fichiers fictifs, en session ordinaire sans droits administrateur.
#
#   1. essai-global.ps1 (environ 70 verifications ; sans domaine si ce PC n'est pas dans un domaine)
#   2. essai-post-quantique.ps1 (poste du domaine seulement)
#   3. nouveautes 0.37 a 0.47 : nom signe, regle « qui peut renommer ou deplacer », verification complete
#   4. protection de l'identite sans domaine par la puce TPM (ECDH P-256), puis retour a la protection d'origine
#   5. avec -AvecYubiKey : identite protegee par la YubiKey (PIV 9d, P-256) et cle de recuperation YubiKey (FIDO2)
#   6. essai-synchro.ps1 (0.47.1 a 0.53.0) : enregistrer, renommer, hors ligne, garde-fous, retrait et retour d'un dossier
#
# Placez ce script a cote de algosafe.exe, algosafe-agent.exe et des autres scripts d'essai (zip de la CI), puis :
#
#   powershell -ExecutionPolicy Bypass -File .\essai-complet.ps1
#
# Options : -Partage "\\serveur\partage\essai-algosafe" (vrai dossier reseau), -AvecYubiKey (YubiKey branchee : Windows
# demandera son code PIN et de la toucher), -SansTpm (ne touche pas a la protection de l'identite), -SansPause.
# Vos reglages (dossiers relies, liste des services, parc, epingles) sont copies avant l'essai et remis a la fin ; l'agent
# installe est relance. Vos vrais dossiers restent relies pendant l'essai : fermez-en les fichiers avant de commencer.
# Pendant l'essai global, l'agent affiche une fenetre « cle de recuperation utilisee » : c'est attendu, cliquez OK.
# Ce qui demande deux comptes, un deuxieme PC, un telephone ou un regard humain est dans le guide des essais.
# Envoyez le fichier resultats-complet.txt indique a la fin (les codes papier y sont masques).

param([string]$Partage = "", [switch]$AvecYubiKey, [switch]$SansTpm, [switch]$SansPause)

$ErrorActionPreference = "Continue"
$env:ALGOSAFE_LANGUE = "fr"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$cli = Join-Path $PSScriptRoot "algosafe.exe"
$agent = Join-Path $PSScriptRoot "algosafe-agent.exe"
$base = Join-Path $env:LOCALAPPDATA "essai-algosafe"
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
New-Item -ItemType Directory -Force -Path $base | Out-Null
$log = Join-Path $base "resultats-complet.txt"
$script:ok = 0; $script:ko = 0; $script:bilan = @()

function Out-Line($t) { Write-Host $t; Add-Content -Path $log -Value $t -Encoding UTF8 }
function Check($name, $cond, $detail = "") {
    if ($cond) { $script:ok++; Out-Line ("  OK     " + $name) }
    else { $script:ko++; Out-Line ("  ECHEC  " + $name + $(if ($detail) { " : " + $detail } else { "" })) }
}
function Skip($name, $why) { Out-Line ("  SAUTE  " + $name + " : " + $why) }
function Mask($s) { $s -replace '\d{6}(-\d{6}){7}', '[code masque]' }
function Run($exe, [string[]]$argv) {
    $out = & $exe @argv 2>&1 | Out-String
    $script:rc = $LASTEXITCODE
    Add-Content -Path $log -Value ((Mask $out.Trim()) -split "`r?`n" | ForEach-Object { "      " + $_ }) -Encoding UTF8
    return $out
}
function Quiet($exe, [string[]]$argv) { & $exe @argv 2>&1 | Out-String }
function Section($t) { Out-Line ""; Out-Line ("----- " + $t) }
function Ajoute-Bilan($nom, $ok, $ko, $note = "") { $script:bilan += [pscustomobject]@{ Partie = $nom; OK = $ok; Echecs = $ko; Note = $note } }

# Lance un autre script d'essai et reprend son BILAN (dernier bloc de son fichier de resultats).
function Sous-Essai($nom, $script, [string[]]$argv, $resultats) {
    $chemin = Join-Path $PSScriptRoot $script
    if (-not (Test-Path $chemin)) { Skip $nom "$script introuvable a cote de ce script"; Ajoute-Bilan $nom 0 0 "saute (script absent)"; return }
    Out-Line ("  lancement de $script " + ($argv -join " "))
    & powershell -NoProfile -ExecutionPolicy Bypass -File $chemin @argv | Out-Null
    $fichier = Join-Path $base $resultats
    if (-not (Test-Path $fichier)) { Check "$nom : fichier de resultats produit" $false $fichier; Ajoute-Bilan $nom 0 1; return }
    $lignes = @(Get-Content -LiteralPath $fichier -Encoding UTF8)
    $debut = 0
    for ($i = $lignes.Count - 1; $i -ge 0; $i--) { if ($lignes[$i] -like "=====*") { $debut = $i; break } }
    $bloc = $lignes[$debut..($lignes.Count - 1)]
    $echecs = @($bloc | Where-Object { $_ -like "  ECHEC*" })
    $nbOk = @($bloc | Where-Object { $_ -like "  OK*" }).Count
    Out-Line ("  $nom : $nbOk OK, " + $echecs.Count + " ECHEC (detail : $fichier)")
    $echecs | ForEach-Object { Out-Line ("    " + $_.Trim()) }
    if (-not ($bloc | Where-Object { $_ -like "BILAN*" })) { Out-Line "    (le script s'est arrete avant son bilan)"; $echecs += "interrompu" }
    Ajoute-Bilan $nom $nbOk $echecs.Count
}

Out-Line ""
Out-Line ("===== Essai complet " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + " | partage : " + $(if ($Partage.StartsWith("\\")) { "reseau" } else { "local simule" }))
foreach ($f in @($cli, $agent)) { if (-not (Test-Path $f)) { Out-Line ("Introuvable : " + $f); if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit 1 } }
Get-ChildItem -Path (Join-Path $PSScriptRoot "*") -Include *.exe, *.ps1 -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
Out-Line ("Programmes testes : " + $PSScriptRoot + " | algosafe " + (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion + " | agent " + (Get-Item -LiteralPath $agent).VersionInfo.ProductVersion)

# Reglages du compte : l'essai relie des dossiers et epingle une liste des services fictifs, que l'agent retiendrait ensuite.
$donnees = Join-Path $env:LOCALAPPDATA "Algosafe"
$copieReglages = Join-Path $base "reglages-avant-$stamp"
$agentAvant = Get-Process algosafe-agent -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Path
function Arreter-Agent() {
    Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
    foreach ($i in 1..20) { if (-not (Get-Process algosafe-agent -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Milliseconds 500 }
}
function Copier-Reglages() {
    New-Item -ItemType Directory -Force -Path $copieReglages | Out-Null
    foreach ($n in @("agent.json", "parc.json", "epingles")) {
        $de = Join-Path $donnees $n
        if (Test-Path -LiteralPath $de) { Copy-Item -LiteralPath $de -Destination $copieReglages -Recurse -Force -ErrorAction Stop }
    }
}
function Remettre-Reglages() {
    Arreter-Agent
    foreach ($n in @("agent.json", "parc.json", "epingles")) {
        $copie = Join-Path $copieReglages $n; $vers = Join-Path $donnees $n
        if (Test-Path -LiteralPath $vers) { Remove-Item -LiteralPath $vers -Recurse -Force -ErrorAction Stop }
        if (Test-Path -LiteralPath $copie) { Copy-Item -LiteralPath $copie -Destination $donnees -Recurse -Force -ErrorAction Stop }
    }
}
Arreter-Agent
try { Copier-Reglages } catch { Out-Line ("Copie de vos reglages impossible, essai non lance : " + $_.Exception.Message); if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit 1 }

try {
$domaine = (Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue).PartOfDomain -eq $true
Out-Line ("Poste : " + $(if ($domaine) { "membre d'un domaine" } else { "hors domaine" }) + " | Windows " + [Environment]::OSVersion.Version)
$commun = @("-SansPause"); if ($Partage -ne "") { $commun += @("-Partage", $Partage) }

# ---------------------------------------------------------------------------------------------
Section "1. Essai global (fonctions de base, sauvegarde, agent, corbeille, versions, parano...)"
$argv = $commun; if (-not $domaine) { $argv += "-HorsDomaine" }
Sous-Essai "Essai global" "essai-global.ps1" $argv "resultats-global.txt"
try { Remettre-Reglages } catch { Out-Line ("  reglages non remis entre deux essais : " + $_.Exception.Message) }   # oublie la liste des services fictive

# ---------------------------------------------------------------------------------------------
Section "2. Protection post-quantique d'un compte du domaine"
if ($domaine) { Sous-Essai "Post-quantique (domaine)" "essai-post-quantique.ps1" $commun "resultats-post-quantique.txt" }
else { Skip "post-quantique du domaine" "poste hors domaine"; Ajoute-Bilan "Post-quantique (domaine)" 0 0 "saute (hors domaine)" }

# ---------------------------------------------------------------------------------------------
Section "3. Nouveautes 0.37 a 0.47 : nom signe, qui peut renommer ou deplacer, verification"
$ok0 = $script:ok; $ko0 = $script:ko
$racinePartage = if ($Partage -ne "") { $Partage } else { Join-Path $base "partage" }
$racine = Join-Path $racinePartage "complet-$stamp"
$annuaire = Join-Path $racine ".algosafe-annuaire"
$cles = Join-Path $base "cles-complet-$stamp"
$travail = Join-Path $base "travail-complet-$stamp"
New-Item -ItemType Directory -Force -Path $racine, $cles, $travail | Out-Null
$fichierId = Join-Path $env:LOCALAPPDATA "Algosafe\identite-sans-domaine.json"
if ($domaine) { $null = Run $cli @("identite", "creer", "--annuaire", $annuaire) }
else {
    if (-not (Test-Path $fichierId)) { $null = Run $cli @("identite", "sans-domaine", "creer", "--nom", "Essai Algosafe", "--annuaire", $annuaire) }
    $null = Run $cli @("identite", "sans-domaine", "publier", "--annuaire", $annuaire)
}
$id = Quiet $cli @("identite", "afficher", "--annuaire", $annuaire)
Check "identite publiee dans l'annuaire de l'essai" ($id -match "Empreinte")
$null = Run $cli @("recuperation", "creer", "--nom", "Recuperation essai", "--sortie", $cles)
$pub = Join-Path $cles "Recuperation essai.pub.json"
$dossier = Join-Path $racine "Avant renommage"
$null = Run $cli @("dossier", "creer", $dossier, "--recuperation", $pub)
Check "dossier cree" ($script:rc -eq 0)
$fic = Join-Path $travail "Note fictive.txt"; Set-Content -LiteralPath $fic -Value "Note fictive." -Encoding UTF8
$null = Run $cli @("chiffrer", $dossier, $fic)
$o = Run $cli @("dossier", "renommer", $dossier, "--nom", "Apres renommage")
$renomme = Join-Path $racine "Apres renommage"
Check "nom signe dans le journal et dossier renomme" (($script:rc -eq 0) -and (Test-Path $renomme) -and -not (Test-Path $dossier))
Check "fichiers lisibles apres renommage" ((Quiet $cli @("lister", $renomme)) -match "Note fictive")
$null = Run $cli @("dossier", "renommer-deplacer", $renomme, "--qui", "proprietaire")
Check "regle « proprietaire seul » signee" ($script:rc -eq 0)
$null = Run $cli @("dossier", "verifier", $renomme)
Check "verification complete des signatures (format 3 et 4)" ($script:rc -eq 0)
Ajoute-Bilan "Nouveautes 0.37-0.47" ($script:ok - $ok0) ($script:ko - $ko0)

# ---------------------------------------------------------------------------------------------
# Change la protection de l'identite sans domaine, verifie qu'elle ouvre toujours le dossier, puis remet l'origine.
function Essai-Protection($nom, $commande, $attendu) {
    $origine = (Get-Content -LiteralPath $fichierId -Raw | ConvertFrom-Json).local.protection
    $null = Run $cli @("identite", "sans-domaine", "protection", $commande)
    if ($script:rc -ne 0) { Check "$nom : protection changee" $false "voir le detail ci-dessus"; return }
    $apres = (Get-Content -LiteralPath $fichierId -Raw | ConvertFrom-Json).local.protection
    Check "$nom : protection $apres (attendu $attendu)" ($apres -like $attendu)
    Check "$nom : le dossier s'ouvre avec la cle protegee" ((Quiet $cli @("lister", $renomme)) -match "Note fictive")
    $retour = if ($origine -like "tpm*") { "tpm" } elseif ($origine -like "cle-de-securite*") { "cle-de-securite" } else { "compte-windows" }
    if ($retour -ne $commande) {
        $null = Run $cli @("identite", "sans-domaine", "protection", $retour)
        Check "$nom : retour a la protection d'origine ($origine)" ($script:rc -eq 0)
    }
}

Section "4. Identite sans domaine protegee par la puce TPM"
$ok0 = $script:ok; $ko0 = $script:ko
if ($SansTpm) { Skip "TPM" "option -SansTpm"; Ajoute-Bilan "TPM" 0 0 "saute (-SansTpm)" }
elseif (-not (Test-Path $fichierId)) { Skip "TPM" "pas d'identite sans domaine sur ce compte (poste du domaine)"; Ajoute-Bilan "TPM" 0 0 "saute (domaine)" }
else {
    Essai-Protection "TPM" "tpm" "tpm-ecdh"
    Ajoute-Bilan "TPM" ($script:ok - $ok0) ($script:ko - $ko0)
}

Section "5. YubiKey : identite (PIV P-256) et cle de recuperation (FIDO2)"
$ok0 = $script:ok; $ko0 = $script:ko
if (-not $AvecYubiKey) { Skip "YubiKey" "relancez avec -AvecYubiKey, YubiKey branchee"; Ajoute-Bilan "YubiKey" 0 0 "saute (sans -AvecYubiKey)" }
else {
    if (Test-Path $fichierId) { Essai-Protection "YubiKey PIV" "cle-de-securite" "cle-de-securite-ecdh:*" }
    else { Skip "YubiKey PIV" "pas d'identite sans domaine sur ce compte" }
    Out-Line "  Touchez la YubiKey quand Windows le demande."
    & $cli recuperation cle-de-securite essai
    Check "cle de recuperation YubiKey : creation et ouverture" ($LASTEXITCODE -eq 0)
    Ajoute-Bilan "YubiKey" ($script:ok - $ok0) ($script:ko - $ko0)
}

Section "6. Synchronisation, hors ligne et garde-fous (0.47.1 a 0.53.0)"
$argv = $commun; if (-not $domaine) { $argv += "-HorsDomaine" }
Sous-Essai "Synchronisation" "essai-synchro.ps1" $argv "resultats-synchro.txt"
}
finally {
    Section "Vos reglages"
    try {
        Remettre-Reglages
        Out-Line "  remis comme avant l'essai"
        if ($agentAvant -and (Test-Path -LiteralPath $agentAvant)) { Start-Process $agentAvant -ArgumentList "demarrer"; Out-Line "  agent relance" }
    } catch { Out-Line ("  NON REMIS : " + $_.Exception.Message + " ; copie gardee dans " + $copieReglages); $script:bilan += [pscustomobject]@{ Partie = "Reglages remis"; OK = 0; Echecs = 1; Note = "voir ci-dessus" } }
}

# ---------------------------------------------------------------------------------------------
Out-Line ""
Out-Line "===== BILAN DE L'ESSAI COMPLET"
$script:bilan | ForEach-Object { Out-Line ("  {0,-28} {1,4} OK {2,4} ECHEC  {3}" -f $_.Partie, $_.OK, $_.Echecs, $_.Note) }
$totOk = ($script:bilan | Measure-Object OK -Sum).Sum; $totKo = ($script:bilan | Measure-Object Echecs -Sum).Sum
Out-Line ("TOTAL : $totOk OK, $totKo ECHEC")
Out-Line "A faire a la main ensuite (voir le guide des essais) : deux comptes, deuxieme PC, certification a l'installation,"
Out-Line "poste d'un autre service, codes de recuperation, deplacement sur le partage, telephone Android, fenetres en anglais."
Out-Line ("Resultats : " + $log)
if (-not $SansPause) { Read-Host "Entree pour fermer" }
