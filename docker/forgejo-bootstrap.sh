#!/bin/sh
set -eu

ENV_FILE="${GODFORGE_BOOTSTRAP_ENV:-/var/lib/gitea/.godforge-bootstrap.env}"

# If tokens were already generated in a previous run and still look valid, skip immediately.
if [ -f "$ENV_FILE" ] && grep -q '^Forgejo__ApiToken=[a-f0-9]\{40\}$' "$ENV_FILE" \
   && grep -q '^ForgejoIdentityProvisioning__AdminApiToken=[a-f0-9]\{40\}$' "$ENV_FILE" \
   && grep -q '^Forgejo__WebhookSecret=[a-f0-9]\{64\}$' "$ENV_FILE"; then
    echo "[forgejo-bootstrap] Existing Forgejo tokens found in $ENV_FILE; reusing."
    exit 0
fi

echo "[forgejo-bootstrap] Waiting for Forgejo HTTP API..."
i=0
while [ "$i" -lt 60 ]; do
    if wget -q -O /dev/null "http://forgejo:3000/api/v1/version"; then
        break
    fi
    i=$((i + 1))
    sleep 1
done

if ! wget -q -O /dev/null "http://forgejo:3000/api/v1/version"; then
    echo "[forgejo-bootstrap] Timed out waiting for Forgejo HTTP API." >&2
    exit 1
fi

gen_hex() {
    head -c "$1" /dev/urandom | od -An -tx1 | tr -d ' \n'
}

ensure_user() {
    username="$1"
    is_admin="$2"
    password="Fg!$(gen_hex 16)"
    if [ "$is_admin" = "true" ]; then
        forgejo admin user create \
            --username "$username" \
            --password "$password" \
            --email "${username}@godforge.local" \
            --must-change-password=false \
            --admin >/dev/null 2>&1 || true
    else
        forgejo admin user create \
            --username "$username" \
            --password "$password" \
            --email "${username}@godforge.local" \
            --must-change-password=false >/dev/null 2>&1 || true
    fi
}

gen_token() {
    username="$1"
    scopes="$2"
    token_name="godforge-root-$(gen_hex 4)"
    forgejo admin user generate-access-token \
        --username "$username" \
        --token-name "$token_name" \
        --scopes "$scopes" \
        --raw | tail -n 1 | tr -d '\r\n '
}

ensure_user "godforge-service" "false"
ensure_user "godforge-provisioner" "true"

SERVICE_TOKEN="$(gen_token "godforge-service" "write:user,write:repository")"
PROVISIONER_TOKEN="$(gen_token "godforge-provisioner" "write:admin,write:user")"
WEBHOOK_SECRET="$(gen_hex 32)"

if [ "${#SERVICE_TOKEN}" -ne 40 ] || [ "${#PROVISIONER_TOKEN}" -ne 40 ]; then
    echo "[forgejo-bootstrap] Failed to generate valid 40-char Forgejo tokens." >&2
    exit 1
fi

TMP_FILE="${ENV_FILE}.tmp"
cat > "$TMP_FILE" <<EOF
Forgejo__ApiToken=${SERVICE_TOKEN}
ForgejoIdentityProvisioning__AdminApiToken=${PROVISIONER_TOKEN}
Forgejo__WebhookSecret=${WEBHOOK_SECRET}
EOF
chmod 640 "$TMP_FILE"
mv "$TMP_FILE" "$ENV_FILE"

echo "[forgejo-bootstrap] Bootstrapped Forgejo 15 service & provisioner tokens cleanly."
