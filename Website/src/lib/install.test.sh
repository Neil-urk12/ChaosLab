#!/bin/sh
# Checks install.sh against stand-in docker and curl commands, so no container runtime or network is needed.
# Run from anywhere: sh Website/src/lib/install.test.sh
set -eu

script="$(cd "$(dirname "$0")" && pwd)/install.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"

# docker: compose works; the volume exists only when STUB_VOLUME is set; the logs hold a setup link.
cat >"$work/bin/docker" <<'EOF'
#!/bin/sh
case "$1 $2" in
"volume inspect") [ -n "${STUB_VOLUME:-}" ] ;;
"compose logs") echo "chaoslab-1  |   http://localhost:8080/install#token=$(printf '%064d' 0 | tr 0 A)" ;;
*) exit 0 ;;
esac
EOF
# curl: the server never answers; a download writes a stub file unless STUB_DOWNLOAD_FAILS is set.
cat >"$work/bin/curl" <<'EOF'
#!/bin/sh
case "$*" in *127.0.0.1*) exit 7 ;; esac
[ -z "${STUB_DOWNLOAD_FAILS:-}" ] || exit 22
while [ "$1" != -o ]; do shift; done
echo 'name: chaoslab' >"$2"
EOF
chmod +x "$work/bin/docker" "$work/bin/curl"
export PATH="$work/bin:$PATH"

check() {
	if eval "$2"; then echo "ok - $1"; else echo "FAIL - $1" >&2 && exit 1; fi
}

cd "$work" && mkdir fresh && cd fresh
out=$(sh "$script" 2>&1)
check 'prints the setup link' 'echo "$out" | grep -q "install#token=A\{64\}"'
check 'writes both secrets to .env' 'grep -q "^CREDENTIALS_KEY=.\{44\}$" chaoslab/.env && grep -q "^POSTGRES_PASSWORD=[0-9a-f]\{48\}$" chaoslab/.env'
check '.env is readable by its owner only' '[ "$(stat -c %a chaoslab/.env 2>/dev/null || stat -f %Lp chaoslab/.env)" = 600 ]'

before=$(cat chaoslab/.env)
echo 'edited' >>chaoslab/compose.yaml
STUB_VOLUME=1 sh "$script" >/dev/null 2>&1
check 'a second run keeps .env' '[ "$(cat chaoslab/.env)" = "$before" ]'
check 'a second run keeps compose.yaml' 'grep -q edited chaoslab/compose.yaml'

cd "$work" && mkdir elsewhere && cd elsewhere
check 'an existing database without its .env stops the install' '! STUB_VOLUME=1 sh "$script" >/dev/null 2>&1 && [ ! -e chaoslab/.env ]'

cd "$work" && mkdir offline && cd offline
check 'a failed download stops the install and leaves no partial file' \
	'! STUB_DOWNLOAD_FAILS=1 sh "$script" >/dev/null 2>&1 && [ -z "$(ls -A chaoslab)" ]'
