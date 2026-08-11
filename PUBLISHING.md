# First public-release checklist

This folder is a **clean public snapshot**, deliberately separate from the original development repository and its history. It has no `.git` directory and its `.gitignore` excludes generated executables, local logs, installer output, and editor state from the public commit. A local build may create ignored output files here; do not stage them.

## Before creating the repository

1. Review [`PUBLIC_RELEASE_AUDIT.md`](PUBLIC_RELEASE_AUDIT.md).
2. Decide whether the MIT License in [`LICENSE`](LICENSE) matches your intent. The current choice is permissive and contribution-friendly.
3. Create a new empty public GitHub repository yourself, for example `evoworks-control`. Do not initialise it with a README, licence, or `.gitignore` on GitHub.
4. In the repository’s settings after the first push, enable:
   - Issues;
   - Discussions (recommended);
   - Private vulnerability reporting; and
   - Dependabot alerts and security updates where available.

## First commit and push

Open PowerShell in this `github` folder, inspect the exact staging set, then run:

```powershell
git init -b main
git status --ignored
git add .
git status
git diff --cached --check
git diff --cached --stat
git commit -m "Initial public release"
git remote add origin https://github.com/YOUR-ACCOUNT/evoworks-control.git
git push -u origin main
```

Verify on GitHub that no `bin/`, `obj/`, `artifacts/`, `.exe`, `.zip`, `.pdb`, local logs, or IDE state appears in the commit.

## After the first push

1. Confirm the **Actions** build and CodeQL workflows run successfully.
2. Review the repository’s Community Standards checklist.
3. Create labels if you want a triage workflow; the supplied issue forms intentionally do not depend on pre-created labels.
4. Build release binaries locally, test on a non-development PC, calculate checksums, and attach the binaries to a GitHub Release. Do not commit them to the repository.
5. Add public-safe screenshots to `screenshots/` in a later commit.
