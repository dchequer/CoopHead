# TrueNAS Self-Hosted Plugin Runner

Builds `CoopHead.Plugin.dll`, `CoopHead.Core.dll` (`net35`), and `coophead-manifest.json` inside `.github/workflows/release-draft.yml` without storing proprietary Cuphead DLLs in GitHub.

## 1. Create a Fine-Grained GitHub PAT (Account Settings, NOT Repo Settings)

Personal Access Tokens live on your **GitHub Profile / Account**:
1. On GitHub, click your **profile avatar** (top-right) -> **Settings**.
2. In the left sidebar (bottom), click **Developer settings** -> **Personal access tokens** -> **Fine-grained tokens** -> **Generate new token**.
3. Configure:
   - **Token name:** `coophead-truenas-runner`
   - **Expiration:** pick a reminder window (e.g. 90 days or 1 year)
   - **Resource owner:** `dchequer`
   - **Repository access:** **Only select repositories** -> pick **`dchequer/CoopHead`**
   - **Permissions -> Repository permissions:**
     - **Administration:** **Read and write** *(required for registering/removing self-hosted runners via API)*
     - **Metadata:** Read-only *(auto-selected)*
4. Click **Generate token** and copy the token (`github_pat_...`).

## 2. Prepare Cuphead `Managed/` DLLs on TrueNAS

Copy the `Managed` folder (`~15 MB`) from any Cuphead install (Windows, macOS, or Linux) onto a TrueNAS dataset:

```text
/mnt/storage/coophead-deps/
└── Cuphead_Data/
    └── Managed/
        ├── Assembly-CSharp.dll
        ├── mscorlib.dll
        └── ...
```

Update the host path in `compose.yaml` to match your pool name, set `GITHUB_RUNNER_PAT` in your TrueNAS environment / `.env`, and deploy `compose.yaml`.

## 3. Enable the Runner in GitHub Repo Settings

Once the container logs show it is listening for jobs (`dchequer/CoopHead -> Settings -> Actions -> Runners` shows an idle `truenas-coophead-...` runner with label `cuphead-deps`):
1. Open **`dchequer/CoopHead` -> Settings -> Secrets and variables -> Actions -> Variables**.
2. Click **New repository variable**:
   - **Name:** `ENABLE_PLUGIN_RELEASE`
   - **Value:** `true`
3. *(Optional)* Set `PLUGIN_RUNNER` if you ever customize the runner labels (defaults to `["self-hosted","cuphead-deps"]`).
4. *(Optional extra safety)* Create an Environment (e.g. `release-plugin`) if you want manual click-approval before `build-plugin` executes.
