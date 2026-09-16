# Authentication Policy

Version 2. Supersedes version 1.

## Client certificates

Client certificates are valid for 30 days, reduced from 90 days in version 1 of this policy.
A certificate that has passed its validity period is rejected at the edge before any application
code runs.

## Certificate rotation

API clients receive 401 errors after a certificate rotation when they present a certificate whose
issuing chain they have not updated. The gateway validates the full chain, not the leaf alone, so a
client that has installed a new leaf certificate but is still pinning or trusting the previous
intermediate fails validation and is rejected as unauthenticated.

The remedy is to distribute the new intermediate alongside the leaf, and to confirm that the client
trust store contains the current chain before the old one is withdrawn.
