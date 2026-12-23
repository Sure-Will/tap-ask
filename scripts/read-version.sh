#!/usr/bin/env bash
# Print the shared app version. Both platforms are always released with this number.
set -euo pipefail
VERSION="$(tr -d '\r\n' < "$(dirname "$0")/../VERSION")"
if [[ ! "$VERSION" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]; then
    echo "VERSION must contain a single X.Y.Z number, got '$VERSION'" >&2
    exit 1
fi
echo "$VERSION"
