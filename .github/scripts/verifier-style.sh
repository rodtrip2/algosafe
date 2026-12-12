#!/usr/bin/env bash
# Hygiène des fichiers suivis (voir .editorconfig) : fins de ligne LF, pas d'espace en fin de ligne, saut de ligne final.
# Contrôle le contenu de l'index git (pas la copie de travail, que git peut convertir en CRLF sous Windows).
# Fichiers générés (packages.lock.json) et fixtures copiées telles quelles exclus.
set -euo pipefail
status=0
while IFS= read -r f; do
  case "$f" in
    */packages.lock.json|tests/Algosafe.Tests/Fixtures/*) continue ;;
  esac
  content=$(git show ":$f" | od -An -tx1 -v | tr -d ' \n')
  [ -n "$content" ] || continue
  case "$content" in *0d0a*) echo "::error file=$f::fins de ligne CRLF"; status=1 ;; esac
  if git show ":$f" | grep -qE '[[:blank:]]+$'; then echo "::error file=$f::espaces en fin de ligne"; status=1; fi
  [ "${content: -2}" = "0a" ] || { echo "::error file=$f::pas de saut de ligne final"; status=1; }
done < <(git ls-files '*.cs' '*.csproj' '*.props' '*.slnx' '*.yml' '*.yaml' '*.ps1' '*.md' '*.json' '*.sh')
exit $status
