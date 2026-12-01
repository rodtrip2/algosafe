@echo off
rem Algosafe : signature d'une version GitHub par l'éditeur, en un double-clic.
rem A placer à côté de algosafe.exe. Le chemin de la clé privée est retenu dans %LOCALAPPDATA%\Algosafe\cle-publication.txt
rem (le chemin seulement : la phrase secrète est demandée à chaque fois et n'est jamais enregistrée).
chcp 65001 >nul
setlocal
title Algosafe - signer une mise à jour

set "EXE=%~dp0algosafe.exe"
if exist "%EXE%" goto cle
where algosafe.exe >nul 2>&1 || goto sansexe
set "EXE=algosafe.exe"

:cle
set "MEMO=%LOCALAPPDATA%\Algosafe\cle-publication.txt"
set "CLE="
if exist "%MEMO%" set /p CLE=<"%MEMO%"
if defined CLE if exist "%CLE%" goto version

:demander
echo Glissez ici votre clé privée (publication.prive.json), puis Entrée :
set "CLE="
set /p "CLE=> "
if not defined CLE goto demander
set "CLE=%CLE:"=%"
if not exist "%CLE%" echo Fichier introuvable.& goto demander
if not exist "%LOCALAPPDATA%\Algosafe" mkdir "%LOCALAPPDATA%\Algosafe"
>"%MEMO%" echo %CLE%

:version
echo.
echo Clé : %CLE%
set "VERSION="
set /p "VERSION=Version à signer (Entrée = la dernière publiée, sinon par exemple v0.13.0) : "
if not defined VERSION set "VERSION=derniere"
echo.
"%EXE%" publication signer %VERSION% --cle "%CLE%"
set "RC=%errorlevel%"
echo.
if "%RC%"=="0" (echo Terminé.) else (echo La signature a échoué : voir le message ci-dessus.)
pause
exit /b %RC%

:sansexe
echo algosafe.exe introuvable : placez ce fichier à côté de algosafe.exe.
pause
exit /b 1
