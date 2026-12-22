# Security policy

## Supported versions

Only the latest release gets security fixes.

## Reporting a vulnerability

- Report it privately [on GitHub](https://github.com/ivenos/jellyfin_inventory/security/advisories/new).
- Don't open a public issue for it.
- Include the version and the steps to reproduce it.
- You get an answer within a week.

## Verifying a release

Each file attached to a release has a signed record of the commit and workflow that built it. The source code archives that GitHub adds have none. Check a file with [GitHub CLI](https://cli.github.com/):

```sh
gh attestation verify <file> -R ivenos/jellyfin_inventory
```

Releases up to 1.4.0 have none.
