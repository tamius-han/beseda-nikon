#!/bin/sh
printf '\033c\033]0;%s\a' Z50 Remote
base_path="$(dirname "$(realpath "$0")")"
"$base_path/beseda-nikon.x86_64" "$@"
