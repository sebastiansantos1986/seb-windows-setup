# Open-source publication checklist

Project creator: **Sebastian Santos**.

Complete every item before making the repository public:

- [ ] Obtain Forcepoint approval to publish the source and branding.
- [ ] Choose an OSI-approved license and add a `LICENSE` file.
- [ ] Confirm whether copyright belongs to Sebastian Santos, Forcepoint, or both.
- [ ] Remove and rotate every SAS URL, token, CID, installation key, tenant URL,
      customer identifier, and internal ticket/reference.
- [ ] Remove proprietary installers, logos, banners, and ServiceUI binaries unless
      redistribution rights are documented.
- [ ] Replace company-specific application definitions with sanitized examples.
- [ ] Review commit history for secrets; deleting only the current file is not enough.
- [ ] Add a private vulnerability-reporting contact to `SECURITY.md`.
- [ ] Document supported Windows and .NET versions.
- [ ] Run dependency/license and secret scans.
- [ ] Publish reproducible build instructions and sanitized example configuration.

Without a license, public source is visible but is not legally open source.

