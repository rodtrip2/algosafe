# Essai de la synchronisation (nouveautes 0.47.1 a 0.53.0) : enregistrement a la maniere de Word, travail hors ligne puis
# retour, fichier efface directement sur le serveur, suppressions et modifications en masse retenues, dossier retire puis
# remis, versions precedentes, dossier Algosafe range dans un autre, fichier en clair protege en ecriture.
# Fichiers fictifs, un seul compte, session ordinaire sans droits administrateur, environ 10 minutes.
#
# Lance par essai-complet.ps1, qui remet ensuite vos reglages. Seul :
#
#   powershell -ExecutionPolicy Bypass -File .\essai-synchro.ps1
#
# Optionnel : -Partage "\\serveur\partage\essai-algosafe" (vrai dossier reseau), -HorsDomaine (identite sans domaine),
# -SansPause. La coupure du reseau est simulee : le partage est vu par une lettre de lecteur (subst), retiree puis remise.
# Envoyez le fichier resultats-synchro.txt indique a la fin.

param([string]$Partage = "", [switch]$HorsDomaine, [switch]$SansPause)

$ErrorActionPreference = "Continue"
$env:ALGOSAFE_LANGUE = "fr"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$cli = Join-Path $PSScriptRoot "algosafe.exe"
$agent = Join-Path $PSScriptRoot "algosafe-agent.exe"
$base = Join-Path $env:LOCALAPPDATA "essai-algosafe"
if ($Partage -eq "") { $Partage = Join-Path $base "partage" }
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$racine = Join-Path $Partage "synchro-$stamp"
$annuaire = Join-Path $racine ".algosafe-annuaire"
$cles = Join-Path $base "cles-synchro-$stamp"
$travail = Join-Path $base "travail-synchro-$stamp"
New-Item -ItemType Directory -Force -Path $base, $racine, $cles, $travail | Out-Null
$log = Join-Path $base "resultats-synchro.txt"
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
function WaitFor([scriptblock]$cond, [int]$seconds = 90) {
    $t = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $t) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 500 }
    return $false
}
function Fictif($name, $text) { $p = Join-Path $travail $name; Set-Content -LiteralPath $p -Value $text -Encoding UTF8; return $p }
function Lister($d = $dossier) { Quiet $cli @("lister", $d) }
# Nombre de fichiers de ce nom sur le partage.
function Exemplaires($nom, $d = $dossier) { [regex]::Matches((Lister $d), "(?m)^" + [regex]::Escape($nom) + " ").Count }
# Contenu d'un fichier tel qu'il est sur le partage (dechiffre dans un dossier neuf, signature verifiee).
function Contenu($nom, $d = $dossier) {
    $sortie = Join-Path $travail ("sortie-" + [Guid]::NewGuid().ToString("N"))
    $null = Quiet $cli @("dechiffrer", $d, $nom, "--sortie", $sortie)
    $f = Join-Path $sortie $nom
    if (Test-Path -LiteralPath $f) { return (Get-Content -LiteralPath $f -Raw -Encoding UTF8).Trim() } else { return "" }
}
function Corbeille() { Quiet $cli @("corbeille", "lister", $dossier) }
$recall = 0x400000   # FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS : contenu pas sur le disque (icone nuage)
$epingle = 0x80000   # FILE_ATTRIBUTE_PINNED : « Toujours conserver sur cet appareil » (coche pleine)
function A-Attribut($chemin, $masque) { ([int](Get-Item -LiteralPath $chemin -Force).Attributes -band $masque) -ne 0 }
$agentLog = Join-Path $env:LOCALAPPDATA "Algosafe\agent.log"
# Lignes du journal de l'agent sur le dossier de cet essai, a partir de la ligne $depuis.
function Journal-Agent($depuis = 0) {
    if (-not (Test-Path $agentLog)) { return "" }
    return (@(Get-Content -LiteralPath $agentLog -Encoding UTF8 | Where-Object { $_ -like "*``[$nom``]*" }) | Select-Object -Skip $depuis) -join "`n"
}
function Lignes-Journal() { if (Test-Path $agentLog) { @(Get-Content -LiteralPath $agentLog -Encoding UTF8 | Where-Object { $_ -like "*``[$nom``]*" }).Count } else { 0 } }
function Arreter-Agent() {
    Get-Process algosafe-agent -ErrorAction SilentlyContinue | Stop-Process -Force
    $null = WaitFor { -not (Get-Process algosafe-agent -ErrorAction SilentlyContinue) } 10
}
function Demarrer-Agent() { Start-Process $agent -ArgumentList "demarrer" }

Out-Line ""
Out-Line ("===== Essai de la synchronisation " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + " | partage : " + $(if ($Partage.StartsWith("\\")) { "reseau" } else { "local simule" }) + $(if ($HorsDomaine) { " | SANS DOMAINE" } else { "" }))
foreach ($f in @($cli, $agent)) { if (-not (Test-Path $f)) { Out-Line ("Introuvable : " + $f); if (-not $SansPause) { Read-Host "Entree pour fermer" }; exit 1 } }
Unblock-File -LiteralPath $cli, $agent -ErrorAction SilentlyContinue
Out-Line ("Programmes testes : algosafe " + (Get-Item -LiteralPath $cli).VersionInfo.ProductVersion + " | agent " + (Get-Item -LiteralPath $agent).VersionInfo.ProductVersion)
Arreter-Agent

# Le partage est vu par une lettre de lecteur libre : la retirer imite une coupure du reseau.
$lettre = [char[]]"XYWVUTSRQP" | Where-Object { -not (Test-Path "${_}:\") -and -not (Get-PSDrive -Name $_ -ErrorAction SilentlyContinue) } | Select-Object -First 1
$lecteur = "${lettre}:"
function Brancher() { $null = & subst.exe $lecteur $racine; return (WaitFor { Test-Path "$lecteur\" } 10) }
function Debrancher() { $null = & subst.exe $lecteur /D; return (WaitFor { -not (Test-Path "$lecteur\") } 10) }

$nom = "Synchro $stamp"
$dossier = "$lecteur\Suivi"
$racineLocale = Join-Path $env:USERPROFILE "Algosafe"
$config = Join-Path $env:LOCALAPPDATA "Algosafe\agent.json"
if (Test-Path $config) { $r = (Get-Content -LiteralPath $config -Raw -Encoding UTF8 | ConvertFrom-Json).LocalRoot; if ($r) { $racineLocale = $r } }
$local = Join-Path $racineLocale $nom

try {
# ---------------------------------------------------------------------------------------------
Out-Line "1. Preparation : un dossier de 14 fiches fictives"
Check "partage vu par une lettre de lecteur" (Brancher)
if ($HorsDomaine) {
    if (-not (Test-Path (Join-Path $env:LOCALAPPDATA "Algosafe\identite-sans-domaine.json"))) { $null = Run $cli @("identite", "sans-domaine", "creer", "--nom", "Essai Algosafe", "--annuaire", $annuaire) }
    $null = Run $cli @("identite", "sans-domaine", "publier", "--annuaire", $annuaire)
} else { $null = Run $cli @("identite", "creer", "--annuaire", $annuaire) }
$null = Run $cli @("recuperation", "creer", "--nom", "Recuperation synchro", "--sortie", $cles)
$pub = Join-Path $cles "Recuperation synchro.pub.json"
$null = Run $cli @("dossier", "creer", $dossier, "--recuperation", $pub)
Check "dossier cree" ($script:rc -eq 0)
foreach ($i in 1..14) { $n = "Fiche {0:00}.txt" -f $i; $null = Quiet $cli @("chiffrer", $dossier, (Fictif $n "Fiche $i, texte d'origine.")) }
Check "14 fiches sur le partage" ([regex]::Matches((Lister), "(?m)^Fiche \d\d\.txt ").Count -eq 14)
$null = Run $agent @("ajouter", $dossier, $nom)
Demarrer-Agent
Check "les fiches apparaissent dans l'Explorateur" (WaitFor { @(Get-ChildItem -LiteralPath $local -Filter "Fiche *.txt" -ErrorAction SilentlyContinue).Count -eq 14 })
Check "jamais ouvertes : sur le partage seulement (icone nuage)" (A-Attribut (Join-Path $local "Fiche 02.txt") $recall)
Check "dossier declare a l'Explorateur (etats sur les icones)" ((Journal-Agent) -match "Racine d.clar.e . l'Explorateur")

# ---------------------------------------------------------------------------------------------
Out-Line "2. Enregistrer et renommer"
$f1 = Join-Path $local "Fiche 01.txt"
$null = Get-Content -LiteralPath $f1 -Raw
# Comme Word : nouveau contenu dans un fichier temporaire, original mis de cote, puis remplace.
$tmp = Join-Path $local "~WRD0001.tmp"; $ancien = Join-Path $local "~WRL0001.tmp"
Set-Content -LiteralPath $tmp -Value "Fiche 1, enregistree comme Word." -Encoding UTF8
Move-Item -LiteralPath $f1 -Destination $ancien
Start-Sleep -Milliseconds 300
Move-Item -LiteralPath $tmp -Destination $f1
Remove-Item -LiteralPath $ancien -Force
Check "enregistrement a la maniere de Word envoye" (WaitFor { (Contenu "Fiche 01.txt") -eq "Fiche 1, enregistree comme Word." })
Check "un seul exemplaire, rien a la corbeille" (((Exemplaires "Fiche 01.txt") -eq 1) -and ((Corbeille) -notmatch "Fiche 01"))
Check "l'ancienne version reste dans les versions precedentes" ((Run $cli @("versions", "lister", $dossier, "Fiche 01.txt")) -match "1\. remplac")
Rename-Item -LiteralPath (Join-Path $local "Fiche 02.txt") -NewName "Fiche 02 renommee.txt"
Check "fichier jamais ouvert renomme sur le partage" (WaitFor { ((Exemplaires "Fiche 02 renommee.txt") -eq 1) -and ((Exemplaires "Fiche 02.txt") -eq 0) })
Check "son contenu est intact" ((Contenu "Fiche 02 renommee.txt") -eq "Fiche 2, texte d'origine.")

# ---------------------------------------------------------------------------------------------
Out-Line "3. Travail hors ligne, puis retour du reseau"
Arreter-Agent
$null = Run $agent @("hors-ligne", $nom, "oui")
Demarrer-Agent
# Sans BitLocker, l'agent ne garde rien en clair : le hors ligne se fait par une copie chiffree, et les icones restent des nuages.
$null = WaitFor { (Journal-Agent) -match "Copie chiffr.e hors ligne :|T.l.charg. pour le hors ligne|Downloaded" }
if ((Journal-Agent) -match "copies hors ligne en mode parano") {
    Out-Line "      (disque sans BitLocker : hors ligne par copie chiffree)"
    Check "hors ligne : copie chiffree de toutes les fiches" ((Journal-Agent) -match "Copie chiffr.e hors ligne : (1[4-9]|[2-9]\d) fichier")
} else {
    Check "hors ligne : toutes les fiches sont sur le poste" (WaitFor { @(Get-ChildItem -LiteralPath $local -Filter "Fiche *.txt" | Where-Object { A-Attribut $_.FullName $recall }).Count -eq 0 } 120)
    Check "marquees « Toujours conserver » (coche pleine)" (WaitFor { A-Attribut (Join-Path $local "Fiche 05.txt") $epingle })
}
$avant = Lignes-Journal
Check "reseau coupe" (Debrancher)
$lu = ""; try { $lu = (Get-Content -LiteralPath (Join-Path $local "Fiche 05.txt") -Raw -Encoding UTF8 -ErrorAction Stop).Trim() } catch { Out-Line ("      lecture : " + $_.Exception.Message) }
Check "un fichier s'ouvre sans reseau" ($lu -eq "Fiche 5, texte d'origine.")
Set-Content -LiteralPath (Join-Path $local "Fiche 03.txt") -Value "Fiche 3, modifiee hors ligne." -Encoding UTF8
Set-Content -LiteralPath (Join-Path $local "Creee hors ligne.txt") -Value "Creee sans reseau." -Encoding UTF8
Check "l'agent constate la coupure" (WaitFor { (Journal-Agent $avant) -match "Synchronisation impossible" })
Check "reseau remis" (Brancher)
Check "modification faite hors ligne envoyee au retour" (WaitFor { (Contenu "Fiche 03.txt") -eq "Fiche 3, modifiee hors ligne." } 180)
Check "fichier cree hors ligne envoye au retour" (WaitFor { (Contenu "Creee hors ligne.txt") -eq "Creee sans reseau." })
Check "aucun conflit, aucun doublon, rien a la corbeille" (((Lister) -notmatch "conflit") -and ((Exemplaires "Fiche 03.txt") -eq 1) -and ((Corbeille) -notmatch "Fiche|Creee"))

# ---------------------------------------------------------------------------------------------
Out-Line "4. Un fichier efface directement sur le serveur, deja ouvert sur ce poste"
Arreter-Agent
$null = Run $agent @("hors-ligne", $nom, "non")
Demarrer-Agent
$null = WaitFor { try { (Get-Content -LiteralPath (Join-Path $local "Fiche 06.txt") -Raw -ErrorAction Stop) -match "Fiche 6" } catch { $false } }
Start-Sleep -Seconds 5
$sec = if ((Lister) -match "(?m)^Fiche 06\.txt .*\(([0-9a-fA-F-]{36}\.sec)\)") { Join-Path $dossier $Matches[1] } else { "" }
if ($sec -and (Test-Path -LiteralPath $sec)) {
    Remove-Item -LiteralPath $sec -Force
    Check "remis sur le partage depuis la copie du poste" (WaitFor { (Contenu "Fiche 06.txt") -eq "Fiche 6, texte d'origine." } 150)
    Check "toujours present sur le poste" (Test-Path -LiteralPath (Join-Path $local "Fiche 06.txt"))
} else { Check "fichier chiffre retrouve sur le partage" $false }

# ---------------------------------------------------------------------------------------------
Out-Line "5. Beaucoup de fichiers supprimes d'un coup sur ce poste"
$avant = Lignes-Journal
Get-ChildItem -LiteralPath $local -Filter "Fiche *.txt" | Where-Object { $_.Name -match "^Fiche (0[4-9]|1[0-4])\.txt$" } | Remove-Item -Force
Check "l'agent retient les suppressions et previent" (WaitFor { (Journal-Agent $avant) -match "ont disparu de ce poste" })
Check "les fiches restent sur le partage, rien a la corbeille" (([regex]::Matches((Lister), "(?m)^Fiche (0[4-9]|1[0-4])\.txt ").Count -eq 11) -and ((Corbeille) -notmatch "Fiche"))

# ---------------------------------------------------------------------------------------------
Out-Line "6. Dossier retire de cet ordinateur, puis remis"
Arreter-Agent
$null = Run $agent @("retirer", $nom)
Check "dossier retire" ($script:rc -eq 0)
$null = Run $agent @("ajouter", $dossier, $nom)
Demarrer-Agent
Check "toutes les fiches reviennent sur le poste" (WaitFor { @(Get-ChildItem -LiteralPath $local -Filter "Fiche *.txt" -ErrorAction SilentlyContinue).Count -eq 14 })
Check "rien n'a disparu du partage" (([regex]::Matches((Lister), "(?m)^Fiche .*\.txt ").Count -eq 14) -and ((Corbeille) -notmatch "Fiche"))

# ---------------------------------------------------------------------------------------------
Out-Line "7. Beaucoup de fichiers modifies d'un coup (comme un rancongiciel)"
$cibles = @(4..14 | ForEach-Object { Join-Path $local ("Fiche {0:00}.txt" -f $_) })
foreach ($c in $cibles) { $null = Get-Content -LiteralPath $c -Raw }
Start-Sleep -Seconds 5
$avant = Lignes-Journal
foreach ($c in $cibles) { Set-Content -LiteralPath $c -Value "ILLISIBLE" -Encoding UTF8 }
Check "l'agent retient les modifications et previent" (WaitFor { (Journal-Agent $avant) -match "ont .t. modifi.s sur ce poste d'un coup" })
Check "les versions d'origine restent sur le partage" (((Contenu "Fiche 04.txt") -eq "Fiche 4, texte d'origine.") -and ((Contenu "Fiche 14.txt") -eq "Fiche 14, texte d'origine."))
$v = Run $cli @("dossier", "verifier", $dossier)
Check "toutes les signatures du dossier sont valides" (($script:rc -eq 0) -and ($v -match "Aucun probl"))
if ($script:ko -gt 0) { Out-Line "      --- fin du journal de l'agent ---"; (Journal-Agent) -split "`n" | Select-Object -Last 80 | ForEach-Object { Out-Line ("      " + $_) } }
Arreter-Agent
$null = Run $agent @("retirer", $nom)

# ---------------------------------------------------------------------------------------------
Out-Line "8. Versions precedentes : plus de dix gardees le meme jour"
foreach ($i in 1..13) { $null = Quiet $cli @("chiffrer", $dossier, (Fictif "Souvent modifiee.txt" "Version $i.")) }
$v = Run $cli @("versions", "lister", $dossier, "Souvent modifiee.txt")
$nb = [regex]::Matches($v, "\d+\. remplac").Count
Check "les 12 versions remplacees sont toutes gardees" ($nb -eq 12) "$nb trouvee(s)"

# ---------------------------------------------------------------------------------------------
Out-Line "9. Dossier Algosafe range dans un autre, fichier en clair protege en ecriture"
$englobant = Join-Path $racine "Englobant"; $interne = Join-Path $englobant "Interne"
New-Item -ItemType Directory -Force -Path $englobant | Out-Null
$null = Run $cli @("dossier", "creer", $interne, "--recuperation", $pub, "--annuaire", $annuaire)
$null = Run $cli @("chiffrer", $interne, (Fictif "Fichier interne.txt" "Interne."), "--annuaire", $annuaire)
$null = Run $cli @("dossier", "creer", $englobant, "--recuperation", $pub, "--annuaire", $annuaire)
Check "dossier cree autour d'un dossier Algosafe existant" ($script:rc -eq 0)
foreach ($n in @("En clair.txt", "Protege en ecriture.txt")) { Set-Content -LiteralPath (Join-Path $englobant $n) -Value "Depose en clair." -Encoding UTF8 }
Set-ItemProperty -LiteralPath (Join-Path $englobant "Protege en ecriture.txt") -Name IsReadOnly -Value $true
$o = Run $cli @("dossier", "en-clair", $englobant, "--annuaire", $annuaire)
Check "seuls les deux vrais fichiers en clair sont signales" (($o -match "En clair\.txt") -and ($o -match "Protege en ecriture") -and ($o -notmatch "Interne|\.sec|journal"))
$null = Run $cli @("dossier", "en-clair", $englobant, "--chiffrer", "oui", "--annuaire", $annuaire)
Check "chiffres et retires, meme celui protege en ecriture" (($script:rc -eq 0) -and -not (Get-ChildItem -LiteralPath $englobant -Filter "*.txt" -Force | Where-Object { $_.Name -match "En clair|Protege" }))
Check "un seul exemplaire de chacun" (((Exemplaires "En clair.txt" $englobant) -eq 1) -and ((Exemplaires "Protege en ecriture.txt" $englobant) -eq 1))
Check "le dossier interne s'ouvre toujours" ((Contenu "Fichier interne.txt" $interne) -eq "Interne.")
}
finally {
    Arreter-Agent
    $null = & subst.exe $lecteur /D 2>&1
}

# ---------------------------------------------------------------------------------------------
Out-Line ""
Out-Line ("BILAN : " + $script:ok + " OK, " + $script:ko + " ECHEC")
Out-Line ("Resultats enregistres dans " + $log)
if (-not $SansPause) { Read-Host "Entree pour fermer" }
