# Changelog

All notable changes to this repository are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Earlier release history is in the git log.

## [Unreleased]

### Added

- `veloxdev --version` prints the CLI version, and `veloxdev doctor` checks the host environment.
- `--http-host` selects the HTTP bind address.
- `--http-token-file` reads the bearer token from a file.
- `--http-rate-limit` and `--http-max-body-bytes` bound HTTP requests.
- TLS for the HTTP transport: `--http-cert` with `--http-cert-password`, or the PEM pair `--http-cert-pem` and `--http-key-pem`.
- `--read-only`, `--allow-tool` and `--deny-tool` restrict the MCP surface.
- `--log-level` and `--log-format` select diagnostic output; `--audit-file` records tool activity.
- `--metrics` plus the `/health`, `/ready` and `/metrics` endpoints expose health and metrics.
- `--max-result-chars`, `--worker-max-memory-mb` and `--save-lock-timeout-ms` set resource limits.
- `--strict-security` enables the stricter profile, including mandatory package signature verification.

### Changed

- The HTTP transport is no longer limited to localhost with a command-line token; bind host, token source, request limits and TLS are configurable.
- Run results, worker memory and save-lock waits are configurable instead of fixed.

### Security

- HTTP access can require a token read from a file, serve TLS, and bound request rate and body size.
- MCP tools can be restricted to a read-only or allow-listed surface.
- Tool activity can be written to an audit file.
- Package signature verification stays opt-in through `--verify-package-signatures`, per-package `requireSignature`, or the `--strict-security` profile.

### Fixed

- An archive save no longer blocks indefinitely when another process holds the lock; `--save-lock-timeout-ms` bounds the wait.
- A long run result is no longer cut off at a fixed character count; `--max-result-chars` sets the limit.
