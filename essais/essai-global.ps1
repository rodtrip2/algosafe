# Essai global Algosafe (PR #5 a #36) : avis de recuperation, services et cadres, dossier personnel,
# sauvegarde, agent, garde-fou, rapport de diagnostic, installation, gros fichiers, corbeille, versions, emplacement signe, mode parano, rechiffrement, fichiers ouverts ailleurs, acces temporaire, journal d'activite, gros fichiers renommes en flux, verification complete. Vrai DPAPI-NG, fichiers fictifs, session ordinaire sans droits administrateur.
# Placez ce script a cote de algosafe.exe et algosafe-agent.exe (artefact de la PR #36, la derniere de la pile), puis :
#
#   powershell -ExecutionPolicy Bypass -File .\essai-global.ps1
#
# Optionnel : -Partage "\\serveur\partage\essai-algosafe" pour essayer sur un vrai dossier reseau.
# PC hors domaine : -HorsDomaine utilise l'identite sans domaine de ce compte (creee au besoin, nom « Essai Algosafe » ;
#   son code papier est masque dans les resultats). -SansPause pour un lancement a distance.
# Pendant l'etape 8, l'agent affiche une fenetre « cle de recuperation utilisee » : c'est attendu, cliquez OK.
# Envoyez le fichier resultats-global.txt indique a la fin.

param([string]$Partage = "", [switch]$HorsDomaine, [switch]$SansPause)

$ErrorActionPreference = "Continue"
# Les vérifications lisent les messages en français : on les force, quelle que soit la langue de Windows.
$env:ALGOSAFE_LANGUE = "fr"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$cli = Join-Path $PSScriptRoot "algosafe.exe"
$agent = Join-Path $PSScriptRoot "algosafe-agent.exe"
$base = Join-Path $env:LOCALAPPDATA "essai-algosafe"
if ($Partage -eq "") { $Partage = Join-Path $base "partage" }
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$racine = Join-Path $Partage "global-$stamp"          # annuaire, liste des services et dossiers de cet essai
$annuaire = Join-Path $racine ".algosafe-annuaire"
$services = Join-Path $racine ".algosafe-services"
$cles = Join-Path $base "cles-global-$stamp"
$travail = Join-Path $base "travail-global-$stamp"
New-Item -ItemType Directory -Force -Path $base, $racine, $cles, $travail | Out-Null
$log = Join-Path $base "resultats-global.txt"
$script:ok = 0; $script:ko = 0

function Out-Line($t) { Write-Host $t; Add-Content -Path $log -Value $t -Encoding UTF8 }
function Check($name, $cond, $detail = "") {
    if ($cond) { $script:ok++; Out-Line ("  OK     " + $name) }
    else { $script:ko++; Out-Line ("  ECHEC  " + $name + $(if ($detail) { " : " + $detail } else { "" })) }
}
# Lance une commande ; la sortie va dans les resultats avec les codes masques.
function Run($exe, [string[]]$argv) {
    $out = & $exe @argv 2>&1 | Out-String
    $script:rc = $LASTEXITCODE
    Add-Content -Path $log -Value (($out.Trim() -replace '\d{6}(-\d{6}){7}', '[code masque]' -split "`r?`n" | ForEach-Object { "      " + $_ }) -join "`r`n") -Encoding UTF8
    return $out
}
function Quiet($exe, [string[]]$argv) { & $exe @argv 2>&1 | Out-String }
function WaitFor([scriptblock]$cond, [int]$seconds = 30) {
    $t = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $t) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 500 }
    return $false
}
function Code($out, $label) { if ($out -match "$label : (\d{6}(-\d{6}){7})") { return $Matches[1] } else { return "" } }
function Fictif($name, $text) { $p = Join-Path $travail $name; Set-Content -LiteralPath $p -Value $text -Encoding UTF8; return $p }
$agentLog = Join-Path $env:LOCALAPPDATA "Algosafe\agent.log"
# Lignes du journal de l'agent depuis la premiere qui mentionne $marker (le nom du dossier de cet essai).
function AgentLogSince($marker) {
    if (-not (Test-Path $agentLog)) { return "" }
    $lines = @(Get-Content -LiteralPath $agentLog -Encoding UTF8)
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -like "*$marker*") { return ($lines[$i..($lines.Count - 1)] -join "`n") } }
    return ""
}
function Joindre-Journal() {
    Out-Line "      --- fin du journal de l'agent ---"
    if (Test-Path $agentLog) { Get-Content -LiteralPath $agentLog -Tail 80 -Encoding UTF8 | ForEach-Object { Out-Line ("      " + ($_ -replace '\d{6}(-\d{6}){7}', '[code masque]')) } }
}

Out-Line ""
Out-Line ("===== Essai global " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + " | " + $env:COMPUTERNAME + " | partage : " + $(if ($Partage.StartsWith("\\")) { "reseau" } else { "local simule" }) + $(if ($HorsDomaine) { " | SANS DOMAINE" } else { "" }))
foreach ($f in @($cli, $agent)) { if (-not (Test-Path $f)) { Out-Line ("Introuvable : " + $f); if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit } }
Unblock-File -LiteralPath $cli, $agent -ErrorAction SilentlyContinue
# Version des exe testés : utile quand plusieurs dossiers d'essai sont côte à côte.
Out-Line ("Programmes testes : " + $PSScriptRoot + " | algosafe " + (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion + " | agent " + (Get-Item -LiteralPath $agent).VersionInfo.ProductVersion)
Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value

# ---------------------------------------------------------------------------------------------
Out-Line "1. Identite et cles de recuperation fictives"
if ($HorsDomaine) {
    # Identite sans domaine de ce compte : creee une seule fois, puis publiee dans l'annuaire de cet essai.
    $fichierId = Join-Path $env:LOCALAPPDATA "Algosafe\identite-sans-domaine.json"
    if (-not (Test-Path $fichierId)) { $null = Run $cli @("identite", "sans-domaine", "creer", "--nom", "Essai Algosafe", "--annuaire", $annuaire) }
    $null = Run $cli @("identite", "sans-domaine", "publier", "--annuaire", $annuaire)
    $sid = (Get-Content -LiteralPath $fichierId -Raw | ConvertFrom-Json).public.sid
    Check "identite sans domaine (K-...)" ($sid -like "K-*")
} else {
    $null = Run $cli @("identite", "creer", "--annuaire", $annuaire)
}
$id = Quiet $cli @("identite", "afficher", "--annuaire", $annuaire)
$empreinte = if ($id -match "Empreinte : ((?:[0-9A-F]{4} ){7}[0-9A-F]{4})") { $Matches[1] } else { "" }
Check "identite creee et empreinte lisible" ($empreinte -ne "")
$codes = @{}
foreach ($n in @("Pole", "Cadre 1", "Cadre 2", "Cadre 3", "Dernier recours")) {
    $o = Run $cli @("recuperation", "creer", "--nom", $n, "--sortie", $cles)
    $codes[$n] = Code $o "CODE PAPIER"
}
Check "cinq cles de recuperation creees" (($codes.Values | Where-Object { $_ -ne "" }).Count -eq 5)
function Pub($n) { Join-Path $cles "$n.pub.json" }
function Priv($n) { Join-Path $cles "$n.prive.json" }

# ---------------------------------------------------------------------------------------------
Out-Line "2. Liste des services (vous jouez le cadre de pole et le cadre de sante)"
$o = Run $cli @("services", "creer", "--services", $services, "--pole-recuperation", (Pub "Pole"), "--dernier-recours", (Pub "Dernier recours"))
Check "liste des services creee" ($script:rc -eq 0)
$empreinteListe = if ($o -match "pingler sur chaque poste : ([0-9A-F]{64})") { $Matches[1] } else { "" }
$null = Run $cli @("services", "epingler", "--services", $services, "--empreinte", "00000000000000000000")
Check "epinglage avec une mauvaise empreinte refuse" ($script:rc -ne 0)
$null = Run $cli @("services", "epingler", "--services", $services, "--empreinte", $empreinteListe)
Check "epinglage avec l'empreinte affichee" (($empreinteListe -ne "") -and ($script:rc -eq 0))
$null = Run $cli @("services", "ajouter", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", "0000 0000", "--recuperation", (Pub "Cadre 1"))
Check "mauvaise empreinte refusee" ($script:rc -ne 0)
$null = Run $cli @("services", "ajouter", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", $empreinte, "--recuperation", (Pub "Cadre 1"))
Check "service ajoute avec l'empreinte verifiee" ($script:rc -eq 0)
$null = Run $cli @("services", "membre", "--services", $services, "--nom", "Essai", "--sid", $sid)
$aff = Run $cli @("services", "afficher", "--services", $services)
Check "liste affichee : cadre, membre, dernier recours" (($aff -match "Cadre 1") -and ($aff -match "membre : $sid") -and ($aff -match "Dernier recours"))

# ---------------------------------------------------------------------------------------------
Out-Line "3. Dossier de service et avis de recuperation"
$dossier = Join-Path $racine "Service"
$o = Run $cli @("dossier", "creer", $dossier)
Check "dossier cree, service par defaut et cles de la liste" (($script:rc -eq 0) -and ($o -match "Service Essai") -and ($o -match "Cadre 1") -and ($o -match "Dernier recours"))
$null = Run $cli @("chiffrer", $dossier, (Fictif "Compte rendu fictif.txt" "Compte rendu fictif."))
$sortie = Join-Path $travail "sortie"
$null = Run $cli @("dechiffrer", $dossier, "Compte rendu fictif.txt", "--sortie", $sortie, "--recuperation", (Priv "Cadre 1"), "--code", $codes["Cadre 1"], "--motif", "essai global")
Check "dechiffrement avec la cle du cadre" (($script:rc -eq 0) -and ((Get-Content -LiteralPath (Join-Path $sortie "Compte rendu fictif.txt") -Raw -ErrorAction SilentlyContinue) -match "fictif"))
$avis = Run $cli @("dossier", "avis", $dossier)
Check "avis signe depose et verifie" (($script:rc -eq 0) -and ($avis -match "Cadre 1") -and ($avis -match "essai global"))

# ---------------------------------------------------------------------------------------------
Out-Line "4. Changement de cadre de sante et re-emballage"
$null = Run $cli @("services", "cadre", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", $empreinte, "--recuperation", (Pub "Cadre 2"))
$o = Run $cli @("dossier", "service", $dossier)
Check "cles du dossier re-emballees (version de cle 2)" (($script:rc -eq 0) -and ($o -match "Cadre 2") -and ($o -match "version de cl. 2"))
$null = Run $cli @("dechiffrer", $dossier, "Compte rendu fictif.txt", "--sortie", $sortie, "--recuperation", (Priv "Cadre 1"), "--code", $codes["Cadre 1"])
Check "l'ancienne cle du cadre n'ouvre plus la version courante" ($script:rc -ne 0)

# ---------------------------------------------------------------------------------------------
Out-Line "5. Dossier personnel"
$perso = Join-Path $racine "Personnel"
$o = Run $cli @("dossier", "creer", $perso, "--personnel")
$codePerso = Code $o "CODE PERSONNEL"
Check "dossier personnel cree, code affiche une fois" (($script:rc -eq 0) -and ($codePerso -ne ""))
$aff = Run $cli @("dossier", "afficher", $perso)
Check "rattache a aucun service, cle de dernier recours ajoutee" (($aff -match "personnel") -and ($aff -match "Dernier recours"))
$null = Run $cli @("chiffrer", $perso, (Fictif "Note personnelle fictive.txt" "Note personnelle fictive."))
$null = Run $cli @("dechiffrer", $perso, "Note personnelle fictive.txt", "--sortie", $sortie, "--recuperation", "personnelle", "--code", $codePerso, "--motif", "essai du code")
Check "le code personnel ouvre le dossier" ($script:rc -eq 0)
$o = Run $cli @("dossier", "code-personnel", $perso)
$nouveauCode = Code $o "CODE PERSONNEL"
$null = Run $cli @("dechiffrer", $perso, "Note personnelle fictive.txt", "--sortie", $sortie, "--recuperation", "personnelle", "--code", $codePerso)
Check "nouveau code : l'ancien est refuse" (($nouveauCode -ne "") -and ($script:rc -ne 0))

# ---------------------------------------------------------------------------------------------
Out-Line "6. Sauvegarde et restauration"
$usb = Join-Path $base "usb-$stamp"
$o = Run $cli @("sauvegarde", "faire", $usb, $dossier, $perso)
Check "deux dossiers sauvegardes" (($script:rc -eq 0) -and ($o -match "dossier personnel"))
Check "aucun nom en clair sur le disque de sauvegarde" (-not (Get-ChildItem -LiteralPath $usb -Recurse | Where-Object { $_.Name -match "fictif|Compte|Note" }))
$restaure = Join-Path $base "restaure-$stamp"
$null = Run $cli @("sauvegarde", "restaurer", $usb, "--vers", $restaure)
$restaures = @(Get-ChildItem -LiteralPath $restaure -Directory -ErrorAction SilentlyContinue)
Check "restauration des deux dossiers" (($script:rc -eq 0) -and ($restaures.Count -eq 2))
$lus = ($restaures | ForEach-Object { Quiet $cli @("lister", $_.FullName) }) -join "`n"
Check "les dossiers restaures s'ouvrent (fichiers lisibles)" (($lus -match "Compte rendu fictif") -and ($lus -match "Note personnelle fictive"))

# ---------------------------------------------------------------------------------------------
Out-Line "6 bis. Fichier depose en clair sur le partage"
Set-Content -LiteralPath (Join-Path $dossier "Liste fictive en clair.txt") -Value "Depose sans Algosafe." -Encoding UTF8
$o = Run $cli @("dossier", "en-clair", $dossier)
Check "fichier en clair detecte" (($script:rc -eq 1) -and ($o -match "Liste fictive en clair"))
$null = Run $cli @("dossier", "en-clair", $dossier, "--chiffrer", "oui")
Check "chiffre et retire du partage" (($script:rc -eq 0) -and -not (Test-Path (Join-Path $dossier "Liste fictive en clair.txt")) -and ((Quiet $cli @("lister", $dossier)) -match "Liste fictive en clair"))

# ---------------------------------------------------------------------------------------------
# (Ancienne etape 7, publication avec une cle a phrase secrete : retiree de l'outil en 0.16.0. La signature des versions se
# verifie avec la mise a jour proposee par l'agent, voir le guide des essais.)

# ---------------------------------------------------------------------------------------------
Out-Line "8. Agent : avis, re-emballage automatique, liste d'acces relue"
$nom = "Global $stamp"
$racineLocale = Join-Path $env:USERPROFILE "Algosafe"   # ou le dossier local choisi a l'installation
$config = Join-Path $env:LOCALAPPDATA "Algosafe\agent.json"
if (Test-Path $config) { $r = (Get-Content -LiteralPath $config -Raw -Encoding UTF8 | ConvertFrom-Json).LocalRoot; if ($r) { $racineLocale = $r } }
$local = Join-Path $racineLocale $nom
$null = Run $agent @("ajouter", $dossier, $nom)
Check "dossier relie a l'agent" ($script:rc -eq 0)
$p = Start-Process $agent -ArgumentList "demarrer" -PassThru
Start-Sleep -Seconds 4
if ($p.HasExited) { Out-Line ("      l'agent s'est arrete tout seul, code de sortie 0x{0:X8}" -f $p.ExitCode) }
Check "le fichier apparait dans l'Explorateur" (WaitFor { Test-Path -LiteralPath (Join-Path $local "Compte rendu fictif.txt") } 40)
Check "l'agent signale l'avis de recuperation (administrateur)" (WaitFor { (AgentLogSince "Global $stamp") -match "AVIS DE R.CUP.RATION" } 60)
$null = Run $cli @("services", "cadre", "--services", $services, "--nom", "Essai", "--cadre", $sid, "--empreinte", $empreinte, "--recuperation", (Pub "Cadre 3"))
# Depuis la 0.44.2, l'agent attend qu'un administrateur confirme (menu du dossier) ; ici, la commande vaut confirmation.
Check "nouveau cadre : l'agent demande confirmation, sans changer les cles" ((WaitFor { (AgentLogSince "Global $stamp") -match "cl.s de r.cup.ration en attente de confirmation" } 150) -and ((Quiet $cli @("dossier", "afficher", $dossier)) -notmatch "Cadre 3"))
$null = Run $cli @("dossier", "service", $dossier)
Check "changement confirme : cles du dossier re-emballees" (($script:rc -eq 0) -and ((Quiet $cli @("dossier", "afficher", $dossier)) -match "Cadre 3"))
Set-Content -LiteralPath (Join-Path $local "Apres changement.txt") -Value "Ecrit apres le changement de cadre." -Encoding UTF8
Check "l'ecriture continue apres le changement de cle" (WaitFor { (Quiet $cli @("lister", $dossier)) -match "Apres changement" } 60)
$journalAgent = AgentLogSince "Global $stamp"
Check "le journal de l'agent montre le changement de cles" ((WaitFor { (AgentLogSince "Global $stamp") -match "Liste d'acc.s modifi.e" } 90) -or $journalAgent -match "Liste d'acc.s modifi.e|Cl.s de r.cup.ration mises . jour")

# ---------------------------------------------------------------------------------------------
Out-Line "8 a. Corbeille : supprime dans l'Explorateur, restaure"
Remove-Item -LiteralPath (Join-Path $local "Apres changement.txt") -Force
Check "le fichier supprime part dans la corbeille" (WaitFor { (Quiet $cli @("corbeille", "lister", $dossier)) -match "Apres changement" } 60)
$null = Run $cli @("corbeille", "restaurer", $dossier, "Apres changement.txt")
Check "restaure depuis la corbeille, il revient dans l'Explorateur" (($script:rc -eq 0) -and (WaitFor { Test-Path -LiteralPath (Join-Path $local "Apres changement.txt") } 60))

# ---------------------------------------------------------------------------------------------
Out-Line "8 b. Emplacement signe : fichier deplace a la main sur le serveur"
New-Item -ItemType Directory -Path (Join-Path $local "Sous-dossier fictif") -Force | Out-Null
Set-Content -LiteralPath (Join-Path $local "Deplace fictif.txt") -Value "Ne doit pas changer de dossier." -Encoding UTF8
$envoye = WaitFor { $l = Quiet $cli @("lister", $dossier); ($l -match "Deplace fictif") -and ($l -match "\[dossier\] Sous-dossier fictif") } 60
Check "fichier et sous-dossier envoyes" $envoye
$l = Quiet $cli @("lister", $dossier)
$secRel = if ($l -match "Deplace fictif\.txt.*\(([0-9a-fA-F-]{36}\.sec)\)") { $Matches[1] } else { "" }
$sousRel = if ($l -match "\[dossier\] Sous-dossier fictif\s+\(([0-9a-fA-F-]{36})\)") { $Matches[1] } else { "" }
if ($secRel -and $sousRel) {
    $depuis = Join-Path $dossier $secRel
    $vers = Join-Path (Join-Path $dossier $sousRel) $secRel
    Move-Item -LiteralPath $depuis -Destination $vers   # deplacement sans Algosafe
    $l = Quiet $cli @("lister", $dossier)
    Check "refuse a son nouvel emplacement" (($l -notmatch "Sous-dossier fictif/Deplace") -and ($l -match "emplacement non sign"))
    Check "l'agent le signale sans l'effacer du poste" ((WaitFor { (AgentLogSince "Global $stamp") -match "refus. sur le partage" } 90) -and (Test-Path -LiteralPath (Join-Path $local "Deplace fictif.txt")) -and -not (Test-Path -LiteralPath (Join-Path $local "Sous-dossier fictif\Deplace fictif.txt")))
    Move-Item -LiteralPath $vers -Destination $depuis   # remis a sa place
} else { Check "fichier et sous-dossier retrouves sur le partage" $false }
Move-Item -LiteralPath (Join-Path $local "Deplace fictif.txt") -Destination (Join-Path $local "Sous-dossier fictif\Deplace fictif.txt")
Check "deplace par l'Explorateur (donc par Algosafe) : accepte" (WaitFor { (Quiet $cli @("lister", $dossier)) -match "Sous-dossier fictif/Deplace fictif" } 60)

# ---------------------------------------------------------------------------------------------
Out-Line "8 c. Mode parano : aucune copie en clair, hors ligne par copie chiffree (environ 4 minutes)"
Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
$null = Run $agent @("parano", $nom, "oui")
$null = Run $agent @("hors-ligne", $nom, "oui")
$p = Start-Process $agent -ArgumentList "demarrer" -PassThru
$copie = Join-Path $env:LOCALAPPDATA "Algosafe\copie-chiffree"
Check "copie chiffree creee" (WaitFor { @(Get-ChildItem -LiteralPath $copie -Recurse -Filter *.sec -ErrorAction SilentlyContinue).Count -ge 2 } 90)
$noms = @(Get-ChildItem -LiteralPath $copie -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "fictif|Compte|Global" })
Check "aucun nom en clair dans la copie chiffree" ($noms.Count -eq 0)
$fichier = Join-Path $local "Compte rendu fictif.txt"
$recall = 0x400000   # FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS : contenu pas sur le disque
Check "rien de dechiffre d'avance malgre « hors ligne »" ((WaitFor { ([int](Get-Item -LiteralPath $fichier).Attributes -band $recall) -ne 0 } 30))
$null = Get-Content -LiteralPath $fichier -Raw
Check "s'ouvre normalement" (([int](Get-Item -LiteralPath $fichier).Attributes -band $recall) -eq 0)
Check "efface du poste environ 2 minutes apres fermeture" (WaitFor { ([int](Get-Item -LiteralPath $fichier).Attributes -band $recall) -ne 0 } 240)
# Partage injoignable : le dossier du partage est renomme le temps de l'essai.
$cache = $dossier + "-injoignable"
try { Rename-Item -LiteralPath $dossier -NewName (Split-Path $cache -Leaf) -ErrorAction Stop; $renomme = $true } catch { $renomme = $false; Out-Line ("      renommage du partage impossible : " + $_.Exception.Message) }
if ($renomme) {
    $texte = ""
    try { $texte = Get-Content -LiteralPath (Join-Path $local "Apres changement.txt") -Raw -ErrorAction Stop } catch { Out-Line ("      lecture : " + $_.Exception.Message) }
    Check "sans partage : ouvert depuis la copie chiffree" ($texte -match "changement de cadre") ((AgentLogSince "Global $stamp") -split "`n" | Select-String "copie chiffr|Ouvert : " | Select-Object -Last 2 | Out-String)
    Rename-Item -LiteralPath $cache -NewName (Split-Path $dossier -Leaf)
}
$null = Run $agent @("parano", $nom, "non")
$null = Run $agent @("hors-ligne", $nom, "non")   # sans BitLocker, le hors ligne garde de toute facon une copie chiffree
Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
$p = Start-Process $agent -ArgumentList "demarrer" -PassThru
Check "mode parano et hors ligne desactives : copie chiffree effacee" (WaitFor { @(Get-ChildItem -LiteralPath $copie -Recurse -Filter *.sec -ErrorAction SilentlyContinue).Count -eq 0 } 90)

# ---------------------------------------------------------------------------------------------
Out-Line "8 d. Rechiffrement apres le changement de cadre (l'ancienne cle de recuperation n'ouvre plus rien)"
function Versions-Cle() { [regex]::Matches((Quiet $cli @("lister", $dossier)), " v(\d+) ") | ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique }
Check "l'agent rechiffre tout avec la derniere cle" (WaitFor { @(Versions-Cle).Count -eq 1 } 120) ("versions de cle vues : " + ((Versions-Cle) -join ", "))
$o = Run $cli @("dossier", "rechiffrer", $dossier)
Check "plus rien a rechiffrer (fichiers, versions, corbeille)" (($script:rc -eq 0) -and ($o -match "0 restant|Aucun acc"))
Check "le journal de l'agent montre le rechiffrement" ((AgentLogSince "Global $stamp") -match "Rechiffrement \((retrait|passage)")

# ---------------------------------------------------------------------------------------------
Out-Line "8 e. Fichier ouvert : marque visible des autres postes"
$ouverts = Join-Path $dossier ".algosafe\ouverts"
$h = $null
try { $h = [IO.File]::Open((Join-Path $local "Compte rendu fictif.txt"), 'Open', 'ReadWrite', 'ReadWrite'); $null = $h.ReadByte() } catch { Out-Line ("      ouverture : " + $_.Exception.Message) }
Check "marque « ouvert » deposee sur le partage" (WaitFor { @(Get-ChildItem -LiteralPath $ouverts -Filter *.json -ErrorAction SilentlyContinue).Count -ge 1 } 120)
$marques = (Get-ChildItem -LiteralPath $ouverts -Filter *.json -ErrorAction SilentlyContinue | Get-Content -Raw) -join ""
Check "la marque ne contient pas le nom du fichier" ($marques -notmatch "Compte rendu")
if ($h) { $h.Close() }
Check "marque retiree a la fermeture" (WaitFor { @(Get-ChildItem -LiteralPath $ouverts -Filter *.json -ErrorAction SilentlyContinue).Count -eq 0 } 120)

# ---------------------------------------------------------------------------------------------
Out-Line "8 f. Journal d'activite et acces temporaire"
$act = Run $cli @("dossier", "activite", $dossier, "--jours", "1")
Check "le journal d'activite liste les creations et ouvertures" (($script:rc -eq 0) -and ($act -match "a cr.{2,6} .{1,4}Compte rendu fictif") -and ($act -match "a ouvert") -and ($act -notmatch "ignor"))
$brut = (Get-ChildItem -LiteralPath (Join-Path $dossier ".algosafe\activite") -Recurse -File -ErrorAction SilentlyContinue | Get-Content -Raw) -join ""
Check "aucun nom en clair dans le journal d'activite sur le partage" (($brut.Length -gt 0) -and ($brut -notmatch "Compte rendu|fictif"))
$null = Run $cli @("dossier", "fin-acces", $dossier, "--sid", $sid, "--date", "2030-01-01")
Check "pas d'acces temporaire pour un administrateur (refuse)" ($script:rc -ne 0)

# ---------------------------------------------------------------------------------------------
Out-Line "8 g. Gros fichier renomme dans l'Explorateur (rechiffre en flux)"
$gros = Join-Path $local "Gros fictif.bin"
$octets = New-Object byte[] (40MB + 123); (New-Object Random 7).NextBytes($octets)
[IO.File]::WriteAllBytes($gros, $octets)
$empreinteGros = (Get-FileHash -LiteralPath $gros -Algorithm SHA256).Hash
Check "gros fichier envoye" (WaitFor { (Quiet $cli @("lister", $dossier)) -match "Gros fictif\.bin" } 120)
Rename-Item -LiteralPath $gros -NewName "Gros fictif renomme.bin"
Check "renomme sur le partage, un seul exemplaire" (WaitFor { $l = Quiet $cli @("lister", $dossier); ($l -match "Gros fictif renomme\.bin") -and ($l -notmatch "Gros fictif\.bin") } 120)
$sortieGros = Join-Path $base "gros-$stamp"
$null = Run $cli @("dechiffrer", $dossier, "Gros fictif renomme.bin", "--sortie", $sortieGros)
$relu = Join-Path $sortieGros "Gros fictif renomme.bin"
Check "contenu identique apres renommage (signature verifiee)" (($script:rc -eq 0) -and (Test-Path -LiteralPath $relu) -and ((Get-FileHash -LiteralPath $relu -Algorithm SHA256).Hash -eq $empreinteGros))
Check "le journal d'activite note le renommage" ((Quiet $cli @("dossier", "activite", $dossier, "--jours", "1")) -match "a d.plac.{1,4} .{1,4}Gros fictif\.bin")
Remove-Item -LiteralPath $sortieGros -Recurse -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------------------------------------
Out-Line "8 h. Verification complete du dossier"
$v = Run $cli @("dossier", "verifier", $dossier)
Check "toutes les signatures sont valides" (($script:rc -eq 0) -and ($v -match "Aucun probl"))

# ---------------------------------------------------------------------------------------------
Out-Line "8 bis. Garde-fou : dossier vide directement sur le serveur"
foreach ($i in 1..3) { Set-Content -LiteralPath (Join-Path $local "Fiche fictive $i.txt") -Value "Fiche $i." -Encoding UTF8 }
$envoyes = WaitFor { (Quiet $cli @("lister", $dossier)) -match "Fiche fictive 3" } 60
Check "trois fiches de plus sur le partage" $envoyes
$secs = @(Get-ChildItem -LiteralPath $dossier -Filter *.sec -File)
$secs | Remove-Item -Force   # suppression directe, sans Algosafe (comme une erreur de droits ou un rancongiciel)
Check "l'agent retient les suppressions et previent" (WaitFor { (AgentLogSince "Global $stamp") -match "disparu du partage sans passer par la corbeille" } 90) ("{0} fichiers supprimes sur le serveur" -f $secs.Count)
Check "les fichiers restent sur le poste" ((Test-Path -LiteralPath (Join-Path $local "Fiche fictive 1.txt")) -and (Test-Path -LiteralPath (Join-Path $local "Compte rendu fictif.txt")))

# ---------------------------------------------------------------------------------------------
Out-Line "8 ter. Rapport de diagnostic masque"
$rapports = Join-Path $base "rapport-$stamp"
$null = Run $agent @("rapport", $rapports)
$zip = Get-ChildItem -LiteralPath $rapports -Filter *.zip -ErrorAction SilentlyContinue | Select-Object -First 1
Check "rapport cree" ($null -ne $zip)
if ($zip) {
    Expand-Archive -LiteralPath $zip.FullName -DestinationPath $rapports -Force
    $texte = Get-Content -LiteralPath (Join-Path $rapports "rapport.txt") -Raw -Encoding UTF8
    $fuites = @("Compte rendu fictif", "Fiche fictive", "Apres changement", "Global $stamp", $env:COMPUTERNAME, $env:USERNAME, $sid) | Where-Object { $texte -match [regex]::Escape($_) }
    Check "aucun nom, poste, utilisateur ni SID complet dans le rapport" ($fuites.Count -eq 0) ("trouve : " + ($fuites -join ", "))
    Check "le rapport contient le journal (etiquettes)" ($texte -match "\[fichier \d+\]")
}

Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1
$null = Run $agent @("retirer", $nom)

# ---------------------------------------------------------------------------------------------
Out-Line "9. Installation dans le profil"
$avant = (Get-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name Algosafe -ErrorAction SilentlyContinue).Algosafe
$null = Run $agent @("installer", "--services", $services, "--empreinte", $empreinteListe)
$installe = Join-Path $env:LOCALAPPDATA "Algosafe\programme\algosafe-agent.exe"
Check "agent et outil copies dans le profil" (($script:rc -eq 0) -and (Test-Path $installe) -and (Test-Path (Join-Path $env:LOCALAPPDATA "Algosafe\programme\algosafe.exe")))
$run = (Get-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name Algosafe -ErrorAction SilentlyContinue).Algosafe
Check "lancement a l'ouverture de session vers la copie installee" ($run -like "*Algosafe\programme\algosafe-agent.exe*") ("valeur : $run")
Check "la copie installee tourne" (WaitFor { Get-Process algosafe-agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installe } } 15)
Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
Out-Line "      (l'agent reste installe ; pour l'enlever : algosafe-agent desinstaller, qui garde identite, cles et partage)"

# ---------------------------------------------------------------------------------------------
Out-Line "10. Gros fichier (40 Mo) et versions precedentes (outil)"
$gros = Join-Path $travail "Gros fichier fictif.bin"
$octets = New-Object byte[] (40MB); (New-Object Random 11).NextBytes($octets); [IO.File]::WriteAllBytes($gros, $octets); $octets = $null
$attendu = (Get-FileHash -LiteralPath $gros -Algorithm SHA256).Hash
$null = Run $cli @("chiffrer", $perso, $gros)
$sortieGros = Join-Path $travail "sortie-gros"
$null = Run $cli @("dechiffrer", $perso, "Gros fichier fictif.bin", "--sortie", $sortieGros)
Check "40 Mo chiffres puis dechiffres a l'identique" (($script:rc -eq 0) -and ((Get-FileHash -LiteralPath (Join-Path $sortieGros "Gros fichier fictif.bin") -Algorithm SHA256).Hash -eq $attendu))
$usb2 = Join-Path $base "usb-gros-$stamp"
$null = Run $cli @("sauvegarde", "faire", $usb2, $perso)
$restaure2 = Join-Path $base "restaure-gros-$stamp"
$null = Run $cli @("sauvegarde", "restaurer", $usb2, "--vers", $restaure2)
$dossierRestaure = @(Get-ChildItem -LiteralPath $restaure2 -Directory -ErrorAction SilentlyContinue) | Select-Object -First 1
$sortieRest = Join-Path $travail "sortie-gros-restaure"
if ($dossierRestaure) { $null = Run $cli @("dechiffrer", $dossierRestaure.FullName, "Gros fichier fictif.bin", "--sortie", $sortieRest) }
Check "gros fichier d'un dossier personnel sauvegarde puis restaure a l'identique" (($null -ne $dossierRestaure) -and (Test-Path (Join-Path $sortieRest "Gros fichier fictif.bin")) -and ((Get-FileHash -LiteralPath (Join-Path $sortieRest "Gros fichier fictif.bin") -Algorithm SHA256).Hash -eq $attendu))
$null = Run $cli @("chiffrer", $dossier, (Fictif "Version fictive.txt" "premiere version"))
$null = Run $cli @("chiffrer", $dossier, (Fictif "Version fictive.txt" "seconde version"))
$v = Run $cli @("versions", "lister", $dossier, "Version fictive.txt")
Check "version precedente listee" ($v -match "1\. remplac")
$null = Run $cli @("versions", "restaurer", $dossier, "Version fictive.txt", "1")
$null = Run $cli @("dechiffrer", $dossier, "Version fictive.txt", "--sortie", (Join-Path $travail "sortie-version"))
Check "version precedente remise" (($script:rc -eq 0) -and ((Get-Content -LiteralPath (Join-Path $travail "sortie-version\Version fictive.txt") -Raw) -match "premiere"))

# ---------------------------------------------------------------------------------------------
if ($script:ko -gt 0) { Joindre-Journal }
Out-Line ""
Out-Line ("BILAN : " + $script:ok + " OK, " + $script:ko + " ECHEC")
Out-Line ("Resultats enregistres dans " + $log)
Out-Line ""
Out-Line "A verifier vous-meme (relancez algosafe-agent, puis clic droit sur l'icone pres de l'horloge) :"
Out-Line "  - « Mon empreinte… » : affiche votre empreinte."
Out-Line "  - « Creer un dossier securise… » dans $racine : service Essai propose ; puis un dossier personnel (code affiche une fois)."
Out-Line "  - Sur un dossier : « Partager… » (membres, roles), « Avis de recuperation », « Retirer de cet ordinateur »."
Out-Line "  - « Sauvegarder maintenant » apres : algosafe-agent sauvegarde <votre disque USB>."
Out-Line "  - « Creer un rapport de diagnostic » : un zip sur le Bureau, a ouvrir pour verifier qu'aucun nom n'y figure."
Out-Line "  - Sur un dossier vide sur le serveur : « Suppressions suspectes (N)… », Non garde tout, Oui supprime du poste."
Out-Line "  - Sur un dossier : « Corbeille du dossier… » (restaurer) et « Versions precedentes d'un fichier… » (remettre une version)."
Out-Line "  - Sur un dossier : « Activite du dossier… » (administrateur) ; « Partager… » > Ajouter avec « Acces temporaire, jusqu'au » (avec un collegue)."
Out-Line "  - Avec un collegue (ou un 2e compte) : ouvrez le meme fichier des deux cotes, une bulle « ouvert sur un autre poste » apparait ; menu « Ouverts sur d'autres postes »."
Out-Line "  - Sur un dossier : « Mode parano » (explication puis activation) ; verrouillez la session (Windows+L) : les fichiers ouverts puis fermes sont effaces du poste."
if (-not $SansPause) { Read-Host "Entree pour fermer" }
