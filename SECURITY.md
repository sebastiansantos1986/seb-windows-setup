# Security policy

Created and initially maintained by **Sebastian Santos**.

Do not report vulnerabilities in a public issue when they expose credentials,
package-source access, enrollment information, or a privilege-escalation path.
Before publishing this repository, replace this paragraph with the private
security-reporting address approved by the project owner.

Production requirements:

- Use read/list-only package-source credentials with short expirations.
- Rotate credentials immediately if they enter source control or logs.
- Code-sign first-party executables.
- Verify downloaded packages using approved hashes or trusted publishers.
- Redact installer credentials from logs.
- Treat configuration files and deployment logs as sensitive operational data.

