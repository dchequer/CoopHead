#!/bin/bash
# Platform: macOS only (Finder double-click entry point for the local two-instance test).
script_dir="$(cd "$(dirname "$0")" && pwd)"
"$script_dir/dev.sh" twin "$@"
result=$?
if [[ $result -ne 0 && -t 0 ]]; then
    read -r -p 'Press Return to close this window... ' _
fi
exit "$result"
