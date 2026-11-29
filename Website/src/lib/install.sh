#!/bin/sh
# ChaosLab installer (FeaturesFlow 2.0), served at https://neil-urk12.github.io/ChaosLab/install.sh.
# Creates ./chaoslab with the release's compose.yaml and a generated .env, starts ChaosLab with Docker or Podman, and
# prints the first-run setup link. It uses no sudo and sends nothing anywhere: it only downloads compose.yaml from
# GitHub and, through compose, the images.
set -eu

# The site fills in its release (Website/src/lib/site.ts).
release=__RELEASE__
compose_url="https://raw.githubusercontent.com/Neil-urk12/ChaosLab/$release/compose.yaml"

fail() {
	printf 'ChaosLab install stopped: %s\n' "$*" >&2
	exit 1
}

# Everything runs from here, so a download cut short runs nothing.
main() {
	for tool in curl openssl; do
		command -v "$tool" >/dev/null 2>&1 || fail "$tool is not installed."
	done
	if command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; then
		runtime=docker
	elif command -v podman >/dev/null 2>&1 && podman compose version >/dev/null 2>&1; then
		runtime=podman
	else
		fail "it needs Docker with the Compose plugin, or Podman with podman-compose or docker-compose."
	fi

	mkdir -p chaoslab
	cd chaoslab

	# An existing compose.yaml may hold the owner's edits, such as BootstrapSetup__PublicUrl.
	if [ -e compose.yaml ]; then
		echo "Keeping the compose.yaml in $PWD."
	else
		curl -fsSL "$compose_url" -o compose.yaml.part || {
			rm -f compose.yaml.part
			fail "could not download $compose_url."
		}
		mv compose.yaml.part compose.yaml
	fi

	if [ -e .env ]; then
		echo "Keeping the .env in $PWD: a new one would cut ChaosLab off from its database and stored credentials."
	else
		# Compose names the volume after the project, not the folder, so an install elsewhere shares it.
		if "$runtime" volume inspect chaoslab_postgres-data >/dev/null 2>&1; then
			fail "a ChaosLab database already exists (volume chaoslab_postgres-data), but $PWD has no .env. Run this from the folder that holds its .env."
		fi
		key=$(openssl rand -base64 32)
		password=$(openssl rand -hex 24)
		(umask 077 && printf 'CREDENTIALS_KEY=%s\nPOSTGRES_PASSWORD=%s\n' "$key" "$password" >.env)
		echo "Created $PWD/.env. Keep it and back it up: ChaosLab cannot read its database or stored credentials without it."
	fi

	"$runtime" compose up -d || fail "compose could not start ChaosLab; its output is above."

	echo "Waiting for ChaosLab to start..."
	i=0
	while [ "$i" -lt 90 ]; do
		# The backend prints the setup link before it starts listening, so a server that answers without one has
		# already been set up.
		up=false
		curl -fsS -o /dev/null http://127.0.0.1:8080/ 2>/dev/null && up=true
		link=$("$runtime" compose logs chaoslab 2>/dev/null | grep -o 'http[^ ]*/install#token=[0-9A-F]\{64\}' | tail -n 1)
		if [ -n "$link" ]; then
			printf '\nChaosLab is running. Within an hour, open this link to create the administrator account:\n\n  %s\n\n' "$link"
			break
		fi
		if [ "$up" = true ]; then
			printf '\nChaosLab is running at http://localhost:8080 and is already set up. Sign in there.\n\n'
			break
		fi
		sleep 2
		i=$((i + 1))
	done
	[ "$i" -lt 90 ] || fail "ChaosLab did not start within three minutes. See: cd $PWD && $runtime compose logs chaoslab"

	echo "To stop it: cd $PWD && $runtime compose down"
}

main
