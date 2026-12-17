#!/bin/sh
set -eu

# Load auto-bootstrapped Forgejo service/provisioner tokens when present and not overridden by env.
BOOTSTRAP_FILE="${GODFORGE_BOOTSTRAP_ENV:-/forgejo-repositories/.godforge-bootstrap.env}"
if [ -f "$BOOTSTRAP_FILE" ]; then
    while IFS='=' read -r key value; do
        key=$(printf '%s' "$key" | tr -d '\r')
        value=$(printf '%s' "$value" | tr -d '\r')
        case "$key" in
            Forgejo__ApiToken) current_val=${Forgejo__ApiToken:-} ;;
            ForgejoIdentityProvisioning__AdminApiToken) current_val=${ForgejoIdentityProvisioning__AdminApiToken:-} ;;
            Forgejo__WebhookSecret) current_val=${Forgejo__WebhookSecret:-} ;;
            *) continue ;;
        esac
        if [ -z "$current_val" ] && [ -n "$value" ]; then
            export "$key=$value"
        fi
    done < "$BOOTSTRAP_FILE"
fi

exec dotnet "$@"
