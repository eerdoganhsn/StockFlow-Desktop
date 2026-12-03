# Public GitHub publication checklist

## Local candidate

- [x] English README, actual WPF screenshots, architecture and ER diagrams, installation and demo instructions, and links to verification reports.
- [x] Version 1.0.0 Release notes, self-contained Windows publish and portable packaging scripts, Inno Setup definition, CI and a manually triggered release workflow.
- [x] Review prospective source and screenshots for account data, credentials, workstation paths, debug output, and private notes.
- [x] Ignore machine-local coding instructions, the original working specification and audit, credential files, logs, database files, and build output.
- [x] Preserve supplied package license and attribution files in the Windows payload.
- [ ] Owner approves the public repository, the intended source license, and the redistribution of the binary package under the applicable third-party terms.
- [ ] Verify clean-VM installation and uninstall, physical devices as appropriate, and the first hosted GitHub Actions run.
- [ ] Owner approves publishing the reviewed draft release and its checksums.

**License recommendation.** MIT is a clear permissive choice for StockFlow's original code. The repository contains no project license grant pending the owner's approval. QuestPDF, SQL Server, Microsoft runtime components, setup tooling, and the other dependencies keep their own terms. [Third-party notices](THIRD_PARTY_NOTICES.md)

## Publication contents

Publish `src/`, `tests/`, `scripts/`, `installer/`, `assets/`, `screenshots/`, `docs/`, `.github/`, and the portable `.vscode/` workspace settings. Include the solution, build and package metadata, EF tool manifest, Docker Compose configuration, example environment file, current documentation and reports. The ignored `artifacts/` folder is local. Attach the setup, ZIP, and SHA-256 manifest to the GitHub release as assets.

## Commands for the owner after approval

These PowerShell commands assume an empty local history on `main`, GitHub CLI installed, and a new GitHub repository. The owner should add the approved license file before staging if choosing an open-source license.

```powershell
gh auth login
$owner = gh api user --jq .login
git add -- .
git diff --cached --check
git status --short
git var GIT_AUTHOR_IDENT
git commit -m "feat: release StockFlow Desktop inventory management system"
gh repo create "$owner/StockFlow-Desktop" --public --source . --remote origin --push
```

After the first hosted CI run succeeds, create the tag and request a draft release. The workflow reads the tag and uploads a verified manifest and assets.

```powershell
git tag -a v1.0.0 -m "StockFlow Desktop 1.0.0"
git push origin refs/tags/v1.0.0
gh workflow run release.yml --ref main -f tag=v1.0.0 -f create_draft=true
gh run list --workflow release.yml --limit 1
```

Check the completed workflow and download the draft assets for review. After approving the draft and its files, publish it with:

```powershell
gh release view v1.0.0
gh release download v1.0.0 --dir artifacts/github-release-review
gh release edit v1.0.0 --draft=false --latest
```

Publishing the repository and making the draft release public are separate actions. [GitHub CLI release commands](https://cli.github.com/manual/gh_release_edit)
