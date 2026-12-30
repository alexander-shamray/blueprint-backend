# Prints a throwaway authority's certificate, a certificate it signed for the names in $1, and that one's key.
# Read on stdin by the shell of the broker's image, so no key is written outside a container and nothing is installed.
set -eu
umask 077
cd "$(mktemp -d)"
{
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=blueprint throwaway cluster" \
    -addext basicConstraints=critical,CA:TRUE -addext keyUsage=critical,keyCertSign -keyout ca.key -out ca.crt
  openssl req -newkey rsa:2048 -nodes -subj "/CN=stores" -keyout tls.key -out tls.csr
  printf 'subjectAltName=%s\nextendedKeyUsage=serverAuth\n' "$1" > tls.ext
  openssl x509 -req -in tls.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 30 -extfile tls.ext -out tls.crt
} >&2
cat ca.crt tls.crt tls.key
