# Removed with the last of: Catalog, Inventory
# shellcheck shell=bash

# Web.Bff binds ServiceIdentityOptions unconditionally, so clearing clientId
# is not an opt-out: it renders a release whose pod refuses to start.
refuses_chart web-bff 'clearing the BFF client id fails the render' 'identity.clientId is required' \
    --set-string 'identity.clientId='
refuses_chart web-bff 'a whitespace-only BFF client id fails the render' 'identity.clientId is required' \
    --set-string 'identity.clientId= '
refuses_chart web-bff 'disabling the BFF client credentials fails the render' \
    'clientCredentials is false' --set identity.clientCredentials=false
