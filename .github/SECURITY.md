# Security policy

## Supported versions

Only the latest release gets security fixes.

## Reporting a vulnerability

- Report it privately [on GitHub](https://github.com/ivenos/jellyfin_inventory/security/advisories/new).
- Don't open a public issue for it.
- Include the version and the steps to reproduce it.
- You get an answer within a week.

## Verifying a release

Every file of a release carries a build provenance signed by GitHub. Check it with [GitHub CLI](https://cli.github.com/):

```sh
gh attestation verify <file> -R ivenos/jellyfin_inventory
```
