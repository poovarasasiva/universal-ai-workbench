# Security

## Reporting a problem

Please do not open a public issue for a vulnerability. Use **Security → Report a vulnerability** on
this repository's GitHub page. If that button is not there, open an issue asking for a private
contact, without details.

## Running it safely

- The `Development` environment allows sign-in as any role with no password. Keep it on your machine.
- The passwords in `docker-compose.yml` and `appsettings.json` are local defaults. Change them anywhere else.
- Keep API keys and connection strings in user secrets, environment variables or a key vault, never in a committed file.

The design and its limits are described in [docs/threat-model.md](docs/threat-model.md).
