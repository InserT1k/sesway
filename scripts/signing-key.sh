# Sourced by apt-repo.sh and rpm-repo.sh. Imports the repository signing key from APT_SIGNING_KEY
# (an armored private key) into a temporary GNUPGHOME and sets $expected to its fingerprint. The
# public half is packaging/linux/sesway-archive-keyring.asc; a key that does not match it is refused.
: "${APT_SIGNING_KEY:?APT_SIGNING_KEY is not set}"
export GNUPGHOME=$(mktemp -d)
trap 'rm -rf "$GNUPGHOME"' EXIT
# A key pasted into the GitHub secret form can lose the empty line after the BEGIN line or gain
# carriage returns; gpg then reports "invalid armor header". Put the key back into armor shape.
key=$(printf '%s\n' "$APT_SIGNING_KEY" | tr -d '\r' | awk '
  /^-----BEGIN PGP/ { print; begin = 1; next }
  begin { begin = 0; if ($0 != "" && $0 !~ /^[A-Za-z-]+: /) print "" }
  { print }')
gpg --batch --quiet --import <<<"$key"
expected=$(gpg --batch --with-colons --show-keys "$root/packaging/linux/sesway-archive-keyring.asc" | awk -F: '/^fpr/{print $10; exit}')
gpg --batch --with-colons --list-secret-keys "$expected" >/dev/null || { echo "APT_SIGNING_KEY does not match the published key" >&2; exit 1; }
