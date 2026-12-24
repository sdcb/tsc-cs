# Security Policy

## Supported versions

Security fixes are provided for the latest `0.2.x` preview release while the project is in its
initial preview phase. Older preview builds are not supported.

## Reporting a vulnerability

Please report security issues **privately** through GitHub's Security Advisories:

1. Open the repository's **Security** tab.
2. Choose **Report a vulnerability** to start a private advisory.

Do not open a public issue, discussion or pull request containing exploit details, credentials,
tokens, private source code or other sensitive material.

Please include, as applicable:

- affected version (`tsc-cs --version` in v0.2.0) and platform/archive name;
- a description of the issue and its impact;
- minimal reproduction steps or a proof of concept;
- any suggested mitigation.

This is a volunteer-run project without a guaranteed response SLA; reports are handled on a
best-effort basis. The maintainers will acknowledge the report, assess impact, coordinate a fix
and credit the reporter in the advisory unless anonymity is requested.

## Scope

In scope:

- the `tsc-cs` command-line compiler and Native AOT executables in v0.2.0 (the next release
  moves the command to `tscs`);
- `tsconfig.json`/JSONC parsing, module resolution and path handling;
- file output behaviour, source-map/declaration emission and crash/hang issues triggered by
  untrusted input;
- the `Sdcb.TypeScriptCS.Core` and `Sdcb.TypeScriptCS.Cli` packages and release archives.

Out of scope:

- vulnerabilities in the pinned upstream `microsoft/typescript-go` or TypeScript projects
  themselves (please report those upstream);
- issues that require running already-trusted code with elevated privileges;
- missing hardening features that have no demonstrated security impact.

Please avoid attaching sensitive data to public issues; sanitize any reproduction files first.
