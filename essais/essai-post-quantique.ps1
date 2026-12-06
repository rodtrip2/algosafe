# Essai de la protection post-quantique d'Algosafe (0.31.0) sur un poste du domaine : cle post-quantique du compte,
# migration d'un dossier existant (nouvelle version de cle + rechiffrement), cle de recuperation passee en post-quantique
# sans changer de code. Vrai DPAPI-NG, fichiers fictifs, session ordinaire sans droits administrateur.
# Placez ce script a cote de algosafe.exe (artefact de la PR), puis :
#
#   powershell -ExecutionPolicy Bypass -File .\essai-post-quantique.ps1
#
# Optionnel : -Partage "\\serveur\partage\essai-algosafe" pour essayer sur un vrai dossier reseau. -SansPause pour un
# lancement a distance. La cle post-quantique de votre compte deja presente sur ce poste (s'il y en a une) est mise de
# cote pendant l'essai puis remise ; celle creee par l'essai est effacee a la fin.
# Envoyez le fichier resultats-post-quantique.txt indique a la fin (les codes papier y sont masques).

param([string]$Partage = "", [switch]$SansPause)

$ErrorActionPreference = "Continue"
$env:ALGOSAFE_LANGUE = "fr"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$cli = Join-Path $PSScriptRoot "algosafe.exe"
$base = Join-Path $env:LOCALAPPDATA "essai-algosafe"
if ($Partage -eq "") { $Partage = Join-Path $base "partage" }
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$racine = Join-Path $Partage "pq-$stamp"
$annuaire = Join-Path $racine ".algosafe-annuaire"
$services = Join-Path $racine ".algosafe-services"
$cles = Join-Path $base "cles-pq-$stamp"
$travail = Join-Path $base "travail-pq-$stamp"
New-Item -ItemType Directory -Force -Path $base, $racine, $cles, $travail | Out-Null
$log = Join-Path $base "resultats-post-quantique.txt"
$script:ok = 0; $script:ko = 0

function Out-Line($t) { Write-Host $t; Add-Content -Path $log -Value $t -Encoding UTF8 }
function Check($name, $cond, $detail = "") {
    if ($cond) { $script:ok++; Out-Line ("  OK     " + $name) }
    else { $script:ko++; Out-Line ("  ECHEC  " + $name + $(if ($detail) { " : " + $detail } else { "" })) }
}
function Run($exe, [string[]]$argv) {
    $out = & $exe @argv 2>&1 | Out-String
    $script:rc = $LASTEXITCODE
    Add-Content -Path $log -Value (($out.Trim() -replace '\d{6}(-\d{6}){7}', '[code masque]' -split "`r?`n" | ForEach-Object { "      " + $_ }) -join "`r`n") -Encoding UTF8
    return $out
}
function Quiet($exe, [string[]]$argv) { & $exe @argv 2>&1 | Out-String }
function Code($out, $label) { if ($out -match "$label : (\d{6}(-\d{6}){7})") { return $Matches[1] } else { return "" } }
function Fictif($name, $text) { $p = Join-Path $travail $name; Set-Content -LiteralPath $p -Value $text -Encoding UTF8; return $p }
function Lu($dir, $name) { Get-Content -LiteralPath (Join-Path $dir $name) -Raw -ErrorAction SilentlyContinue }

Out-Line ""
Out-Line ("===== Essai post-quantique " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + " | partage : " + $(if ($Partage.StartsWith("\\")) { "reseau" } else { "local simule" }))
if (-not (Test-Path $cli)) { Out-Line ("Introuvable : " + $cli); if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit }
Unblock-File -LiteralPath $cli -ErrorAction SilentlyContinue
Out-Line ("Programme teste : algosafe " + (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion)
if (-not (Get-CimInstance Win32_ComputerSystem).PartOfDomain) { Out-Line "Ce poste n'est pas dans un domaine : cet essai concerne les comptes du domaine."; if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit }
$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value

# Cle post-quantique deja presente sur ce poste : mise de cote pendant l'essai.
$clePq = Join-Path $env:LOCALAPPDATA "Algosafe\cle-post-quantique.json"
$miseDeCote = Join-Path $base "cle-post-quantique-avant-essai-$stamp.json"
if (Test-Path $clePq) { Move-Item -LiteralPath $clePq -Destination $miseDeCote -Force; Out-Line "  (cle post-quantique existante mise de cote pendant l'essai)" }

try {
# ---------------------------------------------------------------------------------------------
Out-Line "1. Identite, cles de recuperation et liste des services (cles classiques)"
$null = Run $cli @("identite", "creer", "--annuaire", $annuaire)
$id = Quiet $cli @("identite", "afficher", "--annuaire", $annuaire)
$empreinte = if ($id -match "Empreinte : ([0-9A-F]{4} [0-9A-F]{4} [0-9A-F]{4} [0-9A-F]{4})") { $Matches[1] } else { "" }
Check "identite creee et empreinte lisible" ($empreinte -ne "")
$codes = @{}
foreach ($n in @("Pole", "Cadre", "Dernier recours")) {
    $o = Run $cli @("recuperation", "creer", "--nom", $n, "--sortie", $cles)
    $codes[$n] = Code $o "CODE PAPIER"
}
Check "trois cles de recuperation creees" (($codes.Values | Where-Object { $_ -ne "" }).Count -eq 3)
function Pub($n) { Join-Path $cles "$n.pub.json" }
function Priv($n) { Join-Path $cles "$n.prive.json" }
$o = Run $cli @("services", "creer", "--services", $services, "--pole-recuperation", (Pub "Pole"), "--dernier-recours", (Pub "Dernier recours"))
$empreinteListe = if ($o -match "pingler sur chaque poste : ([0-9A-F]{64})") { $Matches[1] } else { "" }
$null = Run $cli @("services", "epingler", "--services", $services, "--empreinte", $empreinteListe)
$null = Run $cli @("services", "ajouter", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", $empreinte, "--recuperation", (Pub "Cadre"))
$null = Run $cli @("services", "membre", "--services", $services, "--nom", "Essai", "--sid", $sid)
Check "liste des services prete" ($script:rc -eq 0)

# ---------------------------------------------------------------------------------------------
Out-Line "2. Dossier existant, avant la protection post-quantique"
$dossier = Join-Path $racine "Service"
$o = Run $cli @("dossier", "creer", $dossier)
Check "dossier cree" ($script:rc -eq 0)
$null = Run $cli @("chiffrer", $dossier, (Fictif "Ancien compte rendu fictif.txt" "Ancien compte rendu fictif."))
Check "fichier chiffre avec les cles classiques" ($script:rc -eq 0)
$o = Run $cli @("dossier", "post-quantique", $dossier)
Check "sans cle post-quantique : rien a renouveler" (($o -match "Aucun membre de plus") -and ($o -match "0 enveloppe"))

# ---------------------------------------------------------------------------------------------
Out-Line "3. Cle post-quantique du compte"
$o = Run $cli @("identite", "post-quantique", "creer", "--annuaire", $annuaire)
$codePq = Code $o "CODE PAPIER"
Check "cle post-quantique creee, code papier affiche" (($script:rc -eq 0) -and ($codePq -ne "") -and (Test-Path $clePq))
$o = Run $cli @("identite", "post-quantique", "creer", "--annuaire", $annuaire)
Check "deuxieme creation : deja faite" ($o -match "a d.j. sa cl. post-quantique")

# ---------------------------------------------------------------------------------------------
Out-Line "4. Migration du dossier (nouvelle version de cle, rechiffrement)"
$o = Run $cli @("dossier", "post-quantique", $dossier)
Check "nouvelle version de cle avec enveloppe post-quantique" (($script:rc -eq 0) -and ($o -match "enveloppe post-quantique pour $sid"))
Check "fichiers existants rechiffres" ($o -match "rechiffr")
$sortie = Join-Path $travail "sortie"
$null = Run $cli @("dechiffrer", $dossier, "Ancien compte rendu fictif.txt", "--sortie", $sortie)
Check "ancien fichier lisible apres migration" (($script:rc -eq 0) -and ((Lu $sortie "Ancien compte rendu fictif.txt") -match "fictif"))
$null = Run $cli @("chiffrer", $dossier, (Fictif "Nouveau compte rendu fictif.txt" "Nouveau compte rendu fictif."))
$null = Run $cli @("dechiffrer", $dossier, "Nouveau compte rendu fictif.txt", "--sortie", $sortie)
Check "nouveau fichier chiffre et relu" (($script:rc -eq 0) -and ((Lu $sortie "Nouveau compte rendu fictif.txt") -match "fictif"))
$o = Run $cli @("dossier", "post-quantique", $dossier)
Check "deuxieme passage : rien a refaire" ($o -match "Aucun membre de plus")

# ---------------------------------------------------------------------------------------------
Out-Line "5. Compte sans sa cle post-quantique (nouveau poste), puis cle retrouvee par le code papier"
Move-Item -LiteralPath $clePq -Destination (Join-Path $travail "cle-pq-retiree.json") -Force
$sortie2 = Join-Path $travail "sortie2"
$null = Run $cli @("dechiffrer", $dossier, "Nouveau compte rendu fictif.txt", "--sortie", $sortie2)
Check "le compte seul n'ouvre plus le dossier" ($script:rc -ne 0)
$null = Run $cli @("identite", "post-quantique", "restaurer", "--annuaire", $annuaire, "--code", "000000-000000-000000-000000-000000-000000-000000-000000")
Check "mauvais code refuse" ($script:rc -ne 0)
$null = Run $cli @("identite", "post-quantique", "restaurer", "--annuaire", $annuaire, "--code", $codePq)
$null = Run $cli @("dechiffrer", $dossier, "Nouveau compte rendu fictif.txt", "--sortie", $sortie2)
Check "cle retrouvee : dossier de nouveau lisible" (($script:rc -eq 0) -and ((Lu $sortie2 "Nouveau compte rendu fictif.txt") -match "fictif"))

# ---------------------------------------------------------------------------------------------
Out-Line "6. Cle de recuperation passee en post-quantique (meme code papier)"
$o = Run $cli @("recuperation", "post-quantique", "--prive", (Priv "Cadre"), "--code", $codes["Cadre"])
Check "cle du cadre passee en post-quantique" (($script:rc -eq 0) -and ($o -match "le code papier ne change pas") -and (Test-Path (Join-Path $cles "Cadre.prive.ancienne.json")))
$null = Run $cli @("services", "cadre", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", $empreinte, "--recuperation", (Pub "Cadre"))
$o = Run $cli @("dossier", "service", $dossier)
Check "dossier re-emballe pour la nouvelle cle du cadre" ($script:rc -eq 0)
$sortie3 = Join-Path $travail "sortie3"
$null = Run $cli @("dechiffrer", $dossier, "Nouveau compte rendu fictif.txt", "--sortie", $sortie3, "--recuperation", (Priv "Cadre"), "--code", $codes["Cadre"], "--motif", "essai post-quantique")
Check "dechiffrement avec la cle du cadre, meme code" (($script:rc -eq 0) -and ((Lu $sortie3 "Nouveau compte rendu fictif.txt") -match "fictif"))
$o = Run $cli @("dossier", "post-quantique", $dossier)
Check "couverture : votre enveloppe et celle du cadre" ($o -match "Protection post-quantique : 2 enveloppe")

# ---------------------------------------------------------------------------------------------
Out-Line "7. Verification complete"
$o = Run $cli @("dossier", "verifier", $dossier)
Check "toutes les signatures valides" ($script:rc -eq 0)
}
finally {
    # Cle creee par l'essai effacee ; cle d'avant remise.
    Remove-Item -LiteralPath $clePq -Force -ErrorAction SilentlyContinue
    if (Test-Path $miseDeCote) { Move-Item -LiteralPath $miseDeCote -Destination $clePq -Force; Out-Line "  (cle post-quantique d'avant l'essai remise)" }
}

Out-Line ""
Out-Line ("BILAN : " + $script:ok + " OK, " + $script:ko + " ECHEC")
Out-Line ("Resultats enregistres dans " + $log)
if (-not $SansPause) { Read-Host "Entree pour fermer" }
