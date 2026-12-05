# Security policy

## Supported versions

Security fixes are applied to the current 14.x line.

| Component | Supported |
| --- | --- |
| VeloxDev.Cli | 14.x |
| VeloxDev.Core and the adapter/extension packages | 14.x |
| .NET runtime | 8.0 or newer; install a supported release |

The CLI targets `net8.0` and rolls forward, so a host with a newer supported runtime runs it. Use a runtime that is still in support.

Older lines do not receive security fixes. A fix ships as a new patch version; update the package or the tool to receive it.

## Reporting a vulnerability

Report suspected vulnerabilities privately through GitHub Security Advisories:

<https://github.com/Axvser/VeloxDev/security/advisories/new>

Do not open a public issue, discussion or pull request for a suspected vulnerability.

Include, when you can:

- the affected package or tool and its version (`veloxdev --version`, or the package version from NuGet);
- the runtime and operating system (`dotnet --info`);
- the command line, manifest and archive shape that trigger the issue, with secrets and proprietary code removed;
- the observed behavior and the expected behavior.

## Scope

In scope is the code in this repository: VeloxDev.Core, the seven platform adapters, the extensions, the Roslyn generator, the templates and VeloxDev.Cli. For the CLI this includes archive and manifest loading, the stdio and HTTP/SSE MCP transports, HTTP authentication, TLS, tool filtering, request limits, worker isolation, package restore and signature verification.

Out of scope:

- Vulnerabilities in third-party dependencies. Report those to the upstream project.
- The demo applications under `Examples/`, which are samples rather than shipping components.
- Documentation errors and feature requests. Use the issue tracker.
- The `SubRepos/Easel` and `SubRepos/AvalonMarkdown` submodules, which are maintained in their own repositories.

## What not to put in a public issue

Never include:

- bearer tokens, `VELOXDEV_MCP_TOKEN` values or token files;
- certificate passwords, private keys or PEM files;
- NuGet API keys, private feed URLs or feed credentials;
- archive contents, assembly paths, logs or audit files that contain customer data, internal hostnames or personal paths;
- a working exploit before a fix is available.

Reduce a reproducer to the smallest archive and manifest that show the problem.

## Secrets

- Keep the HTTP bearer token in a token file or an environment variable rather than on a command line, where other processes can read it.
- Keep certificate passwords, private keys and PEM files out of the repository.
- Exclusion rules do not make a committed secret safe. If a credential reaches a commit, revoke it first, then rewrite history.
- Treat an archive manifest as privileged input: loading an assembly or restoring a package runs code.

## Response

We aim to acknowledge a private report within five business days and to keep the reporter informed while the issue is assessed. This is a community project without a bug bounty. Please allow time for a fix and a release before public disclosure; reporters who ask to be credited will be credited.
