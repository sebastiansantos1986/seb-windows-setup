# Contributing

Project creator and initial maintainer: **Sebastian Santos**.

Before proposing a change:

1. Do not add credentials, SAS signatures, enrollment tokens, private package
   URLs, customer identifiers, or proprietary installers.
2. Keep x64 and ARM64 behavior equivalent unless the pull request documents a
   vendor limitation.
3. Run `Build-All.ps1` and confirm both deployment configurations match their
   canonical source files.
4. Test UI-only changes with `--dry-run`.
5. Test installer changes on a disposable clean VM and attach sanitized logs.

Changes that affect installer arguments, elevation, package verification,
logging, or registry writes should receive a security review.

