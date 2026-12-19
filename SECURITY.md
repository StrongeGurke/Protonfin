# Security Policy

Protonfin is in beta. Only the latest release receives fixes.

## Reporting a vulnerability

Please do not open a public issue for security problems. Use GitHub's private vulnerability reporting: open the **Security** tab of this repository and choose **Report a vulnerability**.

Include the affected version, your Jellyfin and Proton Drive CLI versions, steps to reproduce, and the impact you see. Never include passwords, session files, or sign-in links.

You can expect an acknowledgement as soon as the maintainers are able, and a fix or mitigation for confirmed issues in a new release.

## Trust model

Only Jellyfin administrators can configure Protonfin. The configured CLI and rclone paths, environment variables, and extra arguments are executed with the permissions of the Jellyfin process, so reports that require administrator access to change these settings are not considered vulnerabilities.

## Scope

In scope: the plugin code in this repository, including path handling, the admin API, and how the Proton Drive CLI is invoked.

Out of scope: vulnerabilities in Jellyfin itself or in the Proton Drive CLI. Please report those to their respective projects.
