# Essai Algosafe SANS DOMAINE avec deux comptes Windows locaux du meme PC (fichiers fictifs uniquement).
# Placez ce script a cote de algosafe.exe et algosafe-agent.exe, dans un dossier lisible par les deux comptes
# (par exemple C:\Users\Public\algosafe-essai), puis lancez les etapes dans l'ordre, chacune dans le bon compte :
#
#   compte 1 : powershell -ExecutionPolicy Bypass -File .\essai-sans-domaine.ps1 -Etape 1
#   compte 2 : powershell -ExecutionPolicy Bypass -File .\essai-sans-domaine.ps1 -Etape 2
#   compte 1 : ... -Etape 3     (ajoute le compte 2 avec l'empreinte qu'il vous lit)
#   compte 2 : ... -Etape 4     (lit et ecrit dans le dossier, puis retrouve son identite avec son code papier)
#   compte 1 : ... -Etape 5     (lit le fichier du compte 2, puis le retire du dossier)
#   compte 2 : ... -Etape 6     (verifie qu'il n'a plus acces)
#
# Pour passer d'un compte a l'autre : changer d'utilisateur (Windows + L), ou depuis le compte 1 :
#   runas /user:<compte 2> "powershell -ExecutionPolicy Bypass -NoExit -File C:\Users\Public\algosafe-essai\essai-sans-domaine.ps1 -Etape 2"
# Facultatif : -Protection tpm | cle-de-securite (etapes 1 a 4) change la protection des cles de ce compte avant l'essai.
# Chaque compte garde ensuite son identite Algosafe (fichier %LOCALAPPDATA%\Algosafe\identite-sans-domaine.json).
# Les codes papier ne sont jamais ecrits dans les resultats. Envoyez resultats-sans-domaine.txt a la fin.

param([Parameter(Mandatory = $true)][ValidateRange(1, 6)][int]$Etape, [string]$Nom = $env:USERNAME,
      [ValidateSet("", "tpm", "cle-de-securite")][string]$Protection = "")

$ErrorActionPreference = "Continue"
# Les vérifications lisent les messages en français : on les force, quelle que soit la langue de Windows.
$env:ALGOSAFE_LANGUE = "fr"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$cli = Join-Path $PSScriptRoot "algosafe.exe"
$commun = Join-Path $PSScriptRoot "essai-sans-domaine"      # « partage » commun aux deux comptes
$annuaire = Join-Path $commun ".algosafe-annuaire"
$dossier = Join-Path $commun "Association"
$travail = Join-Path $env:TEMP "algosafe-essai-sd"
$log = Join-Path $PSScriptRoot "resultats-sans-domaine.txt"
$fichierId = Join-Path $env:LOCALAPPDATA "Algosafe\identite-sans-domaine.json"
New-Item -ItemType Directory -Force -Path $travail | Out-Null
$script:ok = 0; $script:ko = 0

function Out-Line($t) { Write-Host $t; Add-Content -Path $log -Value $t -Encoding UTF8 }
function Check($name, $cond, $detail = "") {
    if ($cond) { $script:ok++; Out-Line ("  OK     " + $name) }
    else { $script:ko++; Out-Line ("  ECHEC  " + $name + $(if ($detail) { " : " + $detail } else { "" })) }
}
function Run([string[]]$argv) {
    $out = & $cli @argv 2>&1 | Out-String
    $script:rc = $LASTEXITCODE
    Add-Content -Path $log -Value (($out.Trim() -replace '\d{6}(-\d{6}){7}', '[code masque]' -split "`r?`n" | ForEach-Object { "      " + $_ }) -join "`r`n") -Encoding UTF8
    return $out
}
# Commande interactive (code papier tape au clavier) : rien n'est capture ni ecrit dans les resultats.
function RunInteractive([string[]]$argv) { & $cli @argv; $script:rc = $LASTEXITCODE }
function Fictif($name, $text) { $p = Join-Path $travail $name; Set-Content -LiteralPath $p -Value $text -Encoding UTF8; return $p }
function MonId() { if (Test-Path $fichierId) { return (Get-Content -LiteralPath $fichierId -Raw | ConvertFrom-Json).public.sid } else { return "" } }
function Empreinte() {
    $o = & $cli @("identite", "afficher", "--annuaire", $annuaire) 2>&1 | Out-String
    if ($o -match "Empreinte : ([0-9A-F ]{39})") { return $Matches[1] } else { return "" }
}
function Identite() {
    if (-not (Test-Path $fichierId)) {
        Out-Line "  Creation de l'identite de ce compte (nom : $Nom). RECOPIEZ LE CODE PAPIER AFFICHE CI-DESSOUS."
        $o = & $cli @("identite", "sans-domaine", "creer", "--nom", $Nom, "--annuaire", $annuaire) 2>&1 | Out-String
        $script:rc = $LASTEXITCODE
        Write-Host $o   # a l'ecran seulement : le code n'est pas ecrit dans les resultats
        Check "identite sans domaine creee" ($script:rc -eq 0 -and (MonId) -like "K-*")
        Read-Host "Code papier recopie ? Entree pour continuer" | Out-Null
        Clear-Host
    }
    $null = Run @("identite", "sans-domaine", "publier", "--annuaire", $annuaire)
    Check "fiche publiee dans l'annuaire" (Test-Path (Join-Path $annuaire ((MonId) + ".json")))
    if ($Protection -ne "") {
        $null = Run @("identite", "sans-domaine", "protection", $Protection)
        Check "protection des cles : $Protection" ($script:rc -eq 0)
    }
}
function Fin() {
    Out-Line ("  Etape $Etape terminee : " + $script:ok + " OK, " + $script:ko + " echec(s).")
    Read-Host "Entree pour fermer" | Out-Null
}

# Chaque etape doit etre lancee dans le bon compte (piege frequent : la fenetre ouverte par runas).
function BonCompte() {
    $f1 = Join-Path $commun "id-compte1.txt"; $f2 = Join-Path $commun "id-compte2.txt"
    $moi = MonId
    if ($Etape -in 3, 5 -and (Test-Path $f1) -and $moi -ne (Get-Content -LiteralPath $f1 -Raw).Trim()) { return "compte 1" }
    if ($Etape -in 4, 6 -and (Test-Path $f2) -and $moi -ne (Get-Content -LiteralPath $f2 -Raw).Trim()) { return "compte 2" }
    if ($Etape -eq 2 -and (Test-Path $f1) -and $moi -ne "" -and $moi -eq (Get-Content -LiteralPath $f1 -Raw).Trim()) { return "compte 2" }
    return ""
}

Unblock-File -LiteralPath $cli -ErrorAction SilentlyContinue
if (-not (Test-Path $cli)) { Write-Host "Introuvable : $cli"; Read-Host "Entree pour fermer"; exit }
Out-Line ("Programme teste : " + $PSScriptRoot + " | algosafe " + (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion)
$attendu = BonCompte
if ($attendu) {
    Write-Host ""
    Write-Host "  Cette etape se lance avec le $attendu, pas avec $env:USERNAME (verifiez avec whoami). Rien n'a ete fait." -ForegroundColor Red
    Read-Host "Entree pour fermer" | Out-Null
    exit 1
}

Out-Line ""
Out-Line ("===== Essai sans domaine, etape $Etape | " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + " | compte " + $(if ($Etape % 2 -eq 1) { "1" } else { "2" }))

switch ($Etape) {
    1 {
        New-Item -ItemType Directory -Force -Path $commun, $annuaire | Out-Null
        # Le compte 2 doit pouvoir ecrire dans le « partage » commun (Utilisateurs : modification).
        icacls $commun /grant "*S-1-5-32-545:(OI)(CI)M" /T /Q | Out-Null
        icacls $PSScriptRoot /grant "*S-1-5-32-545:M" /Q | Out-Null   # fichier de resultats commun
        Identite
        Set-Content -LiteralPath (Join-Path $commun "id-compte1.txt") -Value (MonId) -Encoding ASCII
        $null = Run @("recuperation", "creer", "--nom", "Recuperation-fictive", "--sortie", (Join-Path $travail "cles"))
        $null = Run @("dossier", "creer", $dossier, "--recuperation", (Join-Path $travail "cles\Recuperation-fictive.pub.json"))
        Check "dossier cree par une identite sans domaine" ($script:rc -eq 0)
        $aff = Run @("dossier", "afficher", $dossier)
        Check "proprietaire = identite K-" ($aff -match [regex]::Escape((MonId)))
        $null = Run @("chiffrer", $dossier, (Fictif "Compte rendu fictif.txt" "Contenu fictif du compte 1"))
        Check "fichier chiffre" ($script:rc -eq 0)
        Out-Line "  Passez au compte 2 (etape 2)."
    }
    2 {
        Identite
        Set-Content -LiteralPath (Join-Path $commun "id-compte2.txt") -Value (MonId) -Encoding ASCII
        $null = Run @("lister", $dossier)
        Check "pas encore membre : dossier illisible" ($script:rc -ne 0)
        $e = Empreinte
        Write-Host ""
        Write-Host "  VOTRE EMPREINTE : $e" -ForegroundColor Yellow
        Write-Host "  Lisez-la (au moins les 16 premiers caracteres) au compte 1, qui la tapera a l'etape 3."
        Check "empreinte affichee" ($e -ne "")
    }
    3 {
        $id2 = (Get-Content -LiteralPath (Join-Path $commun "id-compte2.txt") -Raw).Trim()
        Check "identite du compte 2 trouvee" ($id2 -like "K-*")
        $null = Run @("dossier", "ajouter", $dossier, "--sid", $id2, "--role", "redacteur", "--empreinte", "0000 0000")
        Check "empreinte fausse refusee" ($script:rc -ne 0)
        $lue = Read-Host "Empreinte lue par le compte 2 (16 caracteres au moins)"
        $null = Run @("dossier", "ajouter", $dossier, "--sid", $id2, "--role", "redacteur", "--empreinte", $lue)
        Check "compte 2 ajoute comme redacteur" ($script:rc -eq 0)
        $aff = Run @("dossier", "afficher", $dossier)
        Check "compte 2 dans la liste des membres" ($aff -match $id2)
        Out-Line "  Passez au compte 2 (etape 4)."
    }
    4 {
        $l = Run @("lister", $dossier)
        Check "compte 2 lit la liste" ($script:rc -eq 0 -and $l -match "Compte rendu fictif")
        $sortie = Join-Path $travail "lu"
        $null = Run @("dechiffrer", $dossier, "Compte rendu fictif.txt", "--sortie", $sortie)
        Check "compte 2 dechiffre le fichier du compte 1" ((Get-Content -LiteralPath (Join-Path $sortie "Compte rendu fictif.txt") -Raw -ErrorAction SilentlyContinue) -match "Contenu fictif du compte 1")
        $null = Run @("chiffrer", $dossier, (Fictif "Reponse fictive.txt" "Contenu fictif du compte 2"))
        Check "compte 2 (redacteur) ecrit un fichier" ($script:rc -eq 0)
        # Nouveau poste simule : l'identite locale est mise de cote, puis retrouvee avec le code papier.
        Move-Item -LiteralPath $fichierId -Destination ($fichierId + ".essai") -Force
        Write-Host ""
        Write-Host "  Nouveau poste simule : tapez votre CODE PAPIER (etape 2) quand il est demande." -ForegroundColor Yellow
        RunInteractive @("identite", "sans-domaine", "restaurer", "--annuaire", $annuaire, "--id", ((Get-Content -LiteralPath (Join-Path $commun "id-compte2.txt") -Raw).Trim()))
        $restaure = Test-Path $fichierId
        Check "identite retrouvee avec le code papier" $restaure
        if ($restaure) { Remove-Item -LiteralPath ($fichierId + ".essai") -Force }
        else { Move-Item -LiteralPath ($fichierId + ".essai") -Destination $fichierId -Force; Out-Line "      identite d'origine remise en place" }
        $null = Run @("lister", $dossier)
        Check "dossier lisible apres restauration" ($script:rc -eq 0)
        Out-Line "  Passez au compte 1 (etape 5)."
    }
    5 {
        $sortie = Join-Path $travail "lu"
        $null = Run @("dechiffrer", $dossier, "Reponse fictive.txt", "--sortie", $sortie)
        Check "compte 1 lit le fichier signe par le compte 2" ((Get-Content -LiteralPath (Join-Path $sortie "Reponse fictive.txt") -Raw -ErrorAction SilentlyContinue) -match "Contenu fictif du compte 2")
        $null = Run @("dossier", "verifier", $dossier)
        Check "toutes les signatures verifiees" ($script:rc -eq 0)
        $id2 = (Get-Content -LiteralPath (Join-Path $commun "id-compte2.txt") -Raw).Trim()
        $null = Run @("dossier", "retirer", $dossier, "--sid", $id2)
        Check "compte 2 retire (nouvelle cle)" ($script:rc -eq 0)
        $r = Run @("dossier", "rechiffrer", $dossier)
        Check "anciens fichiers rechiffres" ($script:rc -eq 0 -and $r -match "rechiffr\S* avec la cl")
        Out-Line "  Passez au compte 2 (etape 6)."
    }
    6 {
        $null = Run @("lister", $dossier)
        Check "compte 2 retire : dossier illisible" ($script:rc -ne 0)
        Out-Line "  Essai termine. Envoyez $log"
    }
}
Fin
