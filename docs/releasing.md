# Making a release

One script does everything: `scripts/release.ps1`. It builds Curio, runs the same checks as CI, signs the list of
versions and uploads four files as a **test version** (a GitHub pre-release). Copies of Curio
get it when "Get test versions too" is ticked, or when they run a test version themselves, did not untick that box, and no
finished version newer than theirs is out.

## Before every release

1. Set the new number in `Directory.Build.props` (`<Version>`).
2. Write `docs/releases/<version>.md`: a few plain sentences on what is new. Curio's **What's new** shows them.
3. Merge both into `main`. The public keys must be in `src/Curio.Online/Updates/ReleaseKeys.cs`.

A release is always made of `main` as it is on GitHub at that moment. If `main` moves on in between, start again.

## In GitHub Actions

1. Actions → **Release** → **Run workflow**, on `main`, with the version.
2. Before you approve, check two things: the run is on `main`, and **you** started it. If not, reject it.
3. Approve the step that waits for the environment `release`. It signs and publishes.

### Set up once, before the first time

This keeps the key to runs from `main` that you approve. Do it after the repository is public: for a private repository
GitHub offers required reviewers only with a paid plan. In the repository on GitHub:

1. **Settings** → **Environments** → **New environment**, named `release`.
2. Tick **Required reviewers** and add yourself. Leave **Prevent self-review** off, or you cannot approve your own run.
   If **Required reviewers** is not offered, stop and do not add the key.
3. Untick **Allow administrators to bypass configured protection rules**. Save the protection rules.
4. Under **Deployment branches and tags** choose **Selected branches and tags**, and add one branch rule: `main`.
5. Under **Environment secrets** add `CURIO_UPDATE_KEY` with the everyday private key.

The key is a secret of the **environment** only. Never add it under **Secrets and variables** → **Actions** as a
repository secret: any workflow on any branch could read it there.

## On your PC

Needed:

- the .NET SDK, the C++ build tools and Git, as for any local build;
- PowerShell 7. If `pwsh` is not found: `winget install Microsoft.PowerShell`;
- the GitHub CLI for the upload (`winget install GitHub.cli`, then `gh auth login`);
- `origin` pointing at `github.com/RAZUMNO/Curio`;
- FFmpeg in `artifacts/ffmpeg` (next section).

### FFmpeg

Take `ffmpeg-win64` **only from a CI run on `main` of this repository, started by a push**. Never take it from the run
of a pull request: a stranger's pull request can make a file of the same name with their own programs in it.

With `gh`, in the repository (delete an old `artifacts/ffmpeg` first):

```powershell
gh run list --repo RAZUMNO/Curio --workflow ci.yml --branch main --event push --status success --limit 5
gh run download <run id> --repo RAZUMNO/Curio --name ffmpeg-win64 --dir artifacts/ffmpeg
```

Or on the web page: **Actions** → **CI**, filter by branch `main` and event `push`, open the newest green run, download
`ffmpeg-win64` under **Artifacts** and unpack it into `artifacts/ffmpeg`, so that `artifacts/ffmpeg/ffmpeg.exe` is there.

### Make the release

Then, in `pwsh`, in the repository, on an up-to-date `main` without changes:

```powershell
./scripts/release.ps1 -Version 0.1.0 -KeyFile <path to the private key>
```

Keep the key file outside the repository. Without `gh`, or without the right to upload, the script stops before
uploading and says where the four files are and which page to open.

The steps can be run one at a time with `-Phase Build`, `-Phase Sign` and `-Phase Publish`. `Build` needs no key.

To try a setup file from a branch that is not merged yet, use `-Phase Build -Trial`. What it makes can never be signed
or uploaded.

## After the upload

Test the version on a PC (`docs/windows-smoke/MU.md`). When it is a finished version, open the release on
GitHub and untick **Set as a pre-release**: the same files become the finished version, and everybody gets it.

**Leave the mark on a version that is only a step towards one**, such as all of 0.x before 1.0, also when it is good. People who
run test versions stop getting them at the first version without the mark, unless they tick "Get test versions too" there or
had ticked it on an earlier finished version.

### Taking a version back

Delete its release on GitHub, but **keep the tag**, so that the number is never used again. This stops new downloads
only: copies of Curio that have the version already keep it. The repair is a new release with a **higher** number.

## Changing the keys

Curio accepts two keys: the everyday key and the spare, both in `src/Curio.Online/Updates/ReleaseKeys.cs`. Change them
when the everyday private key is lost, or somebody else may know it.

1. From then on the **spare signs every release**. Its private half is now the everyday one: put it into the secret
   `CURIO_UPDATE_KEY` of the environment `release`, or give it with `-KeyFile`.
2. Make one new spare, with a file path outside the repository:
   `dotnet run --project tools/Curio.Release -- keygen <path to the new private key>`. It prints the public key. Keep the
   private file offline.
3. In `ReleaseKeys.cs`, keep the public key of the old spare, put the new spare's beside it, and remove the old everyday
   key.
4. Make a release as usual, with a higher version.

**Never sign with a key that the first public version does not carry.** A PC that was off for a while sees only the newest
release, and its Curio does not know a newer key. So the new spare cannot sign anything while versions without it are
still installed somewhere.

The script holds you to this: when it signs, the signature must also fit one of the keys of **every** released version
(every `v…` tag on GitHub), or it stops and names the version. If both of the first two private keys are lost or known to
somebody else, no release can reach the installed copies: everyone has to install by hand once, and the check in
`scripts/release.ps1` has to be changed on purpose.

## If something goes wrong

- **A draft is left over** (the upload broke off): delete it on the releases page and run `-Phase Publish` again.
- **The app does not accept the signed list:** the private key does not belong to a public key in `ReleaseKeys.cs`.
- **The signature fits no key of an earlier version:** the key is one that this version does not carry. See
  [Changing the keys](#changing-the-keys).
- **Changed since it was built:** run the whole script again.
