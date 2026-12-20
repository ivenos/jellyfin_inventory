#!/bin/bash
# Lists the shell scripts in git for ShellCheck and shfmt, each followed by a NUL.
set -euo pipefail

git ls-files -z | while IFS= read -r -d '' file; do
    [ -f "$file" ] || continue
    if [[ $file == *.sh ]] || awk '
        FNR == 1 && $0 ~ "^#!.*[/ ](ash|bash|dash|ksh|sh)( |$)" || /^#[ \t]*shellcheck[ \t].*shell=/ { found = 1; exit }
        !/^(#|$)/ { exit }
        END { exit !found }
    ' "./$file"; then
        printf '%s\0' "$file"
    fi
done
