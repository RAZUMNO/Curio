# Making a release

One script does everything: `scripts/release.ps1`. It builds Curio, runs the same checks as CI, signs the list of
versions and uploads four files as a **test version** (a GitHub pre-release). Only copies of Curio with "Get test
versions too" switched on get it.

## Before every release

1. Set the new number in `Directory.Build.props` (`<Version>`).
2. Write `docs/releases/<version>.md`: a few plain sentences on what is new. Curio's **What's new** shows them.
3. Merge both into `main`. The public keys must be in `src/Curio.Online/Updates/ReleaseKeys.cs`.

## In GitHub Actions

1. Actions → **Release** → **Run workflow**, on `main`, with the version.
2. Approve the step that waits for the environment `release`. It signs and publishes.

Once, before the first time: make the environment `release` in the repository's settings with yourself as required
reviewer, and add the everyday private key as its secret `CURIO_UPDATE_KEY`.

## On your PC

Needed:

- the .NET SDK, the C++ build tools and Git, as for any local build;
- PowerShell 7. If `pwsh` is not found: `winget install Microsoft.PowerShell`;
- the GitHub CLI for the upload (`winget install GitHub.cli`, then `gh auth login`);
- FFmpeg in `artifacts/ffmpeg`: download `ffmpeg-win64` from a CI run of this commit's `scripts/ffmpeg` and unpack it
  there, so that `artifacts/ffmpeg/ffmpeg.exe` is there.

Then, in `pwsh`, in the repository, on an up-to-date `main` without changes:

```powershell
./scripts/release.ps1 -Version 0.1.0 -KeyFile <path to the private key>
```

Keep the key file outside the repository. Without `gh`, or without the right to upload, the script stops before
uploading and says where the four files are and which page to open.

The steps can be run one at a time with `-Phase Build`, `-Phase Sign` and `-Phase Publish`. `Build` needs no key.

## After the upload

Test the version on a PC (`docs/windows-smoke/MU.md`). When it is good, open the release on GitHub and untick
**Set as a pre-release**: the same files become the released version. To withdraw a version, delete its release.

## If something goes wrong

- **A draft is left over** (the upload broke off): delete it on the releases page and run `-Phase Publish` again.
- **The app does not accept the signed list:** the private key does not belong to a public key in `ReleaseKeys.cs`.
- **Changed since it was built:** run the whole script again.
