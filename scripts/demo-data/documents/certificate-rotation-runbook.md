# Certificate Rotation Runbook (Demo, fictional)

This document is fictional demo content for the AI Workbench.

## Validity
Client certificates are valid for 90 days and must be rotated at least 14 days before they expire.

## Steps
1. Issue the new certificate together with its full intermediate chain.
2. Publish the chain to the authentication service.
3. Invalidate the cached certificate bundle.
4. Watch HTTP 401 rates for 30 minutes.

## Why API clients see 401 after a rotation
If the intermediate certificate is missing from the chain, clients that pin the full chain cannot complete the TLS handshake and requests fail authentication.
