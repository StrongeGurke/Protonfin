# Security Policy

Protonfin is in beta. Only the latest release receives fixes.

| Version | Supported |
| --- | --- |
| Latest release | Yes |
| Older releases | No, please update |

## Reporting a vulnerability

Please do not open a public issue for security problems. Use GitHub's private vulnerability reporting: open the **Security** tab of this repository and choose **Report a vulnerability**.

Include the affected version, your Jellyfin and Proton Drive CLI versions, steps to reproduce, and the impact you see. Never include passwords, session files, or sign-in links.

## What to expect

- An acknowledgement as soon as the maintainers are able, normally within a week.
- An assessment and, for confirmed issues, a fix or mitigation in a new release. Please allow a reasonable time before disclosing details publicly.
- Credit in the release notes if you want it.

Good faith research that follows this policy, avoids harming other people's data, and uses only your own test systems will not be pursued.

## Verifying releases

Release assets come with a `SHA256SUMS.txt` file and a build provenance attestation created by the release workflow. You can verify a download with `gh attestation verify <file> --repo StrongeGurke/Protonfin`.

## Trust model

Only Jellyfin administrators can configure Protonfin. The configured CLI and rclone paths, environment variables, and extra arguments are executed with the permissions of the Jellyfin process, so reports that require administrator access to change these settings are not considered vulnerabilities.

## Scope

In scope: the plugin code in this repository, including path handling, the admin API, and how the Proton Drive CLI is invoked.

Out of scope: vulnerabilities in Jellyfin itself or in the Proton Drive CLI. Please report those to their respective projects.
