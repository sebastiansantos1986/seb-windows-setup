# Production security actions

The application code now redacts enrollment values from installer command logs.
The following operational actions still require Forcepoint-controlled credentials
or infrastructure and cannot be completed by the build itself:

1. Rotate the Azure Blob SAS and vendor enrollment tokens that were previously
   stored or distributed in plaintext.
2. Replace the container SAS with a read-and-list-only token, use the shortest
   practical expiry, and scope it only to the packages container.
3. Code-sign `WindowsSetupAssistant.exe` (x64 and ARM64) and
   `ForcepointSetup.exe` with the corporate code-signing certificate before
   creating the Intune package.
4. Add package hash or trusted-publisher enforcement before relying on a remote
   package source as a long-term production control.

## Falcon clean-install test

Use a disposable test machine on which Falcon is not already installed. A dry
run cannot validate the CID or the vendor installer because dry-run mode does
not download or execute packages.

The expected production log sequence is:

- Falcon blob folder discovered
- `FalconSensor.exe` selected
- CID `.txt` companion discovered and downloaded
- `Read installer credential ... (value hidden)`
- installer command with `CID=***REDACTED***`
- successful installer exit code

If the companion file is absent or empty, deployment now stops with an explicit
error instead of executing Falcon with the literal `{cid_file}` placeholder.
