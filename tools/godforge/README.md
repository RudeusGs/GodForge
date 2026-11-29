# GodForge asset CLI

FR-23.1, FR-23.3–5 and PA-001/004/005 require a versioned reference for each protected resource. The developer chooses each file explicitly. Git stores the repository ID, relative path, asset ID and positive immutable version number in `.godforge/assets.json`. Repository readers can discover paths and compare version references. Authenticated resolution provides checksums and enforces current access on historical reads. The API, Git and private storage retain their existing ownership boundaries.

The CLI runs on Node 22+ with Git. Run it from the root of a normal Git clone. Set `GODFORGE_API` to the trusted GodForge API origin (HTTPS, or HTTP on local loopback). Supply a short-lived GodForge access token through `GODFORGE_TOKEN` from a trusted session or secret injector. It is never written by the CLI or sent to Forgejo, MinIO or a repository-provided address. The CLI uses the existing identity session. Dedicated scoped device authorization is pending.

From the GodForge checkout, resolve the CLI path, then switch to your Godot repository before running these commands:

```powershell
$gf = (Resolve-Path './tools/godforge/godforge.mjs').Path
Set-Location 'path/to/your/godot-project'
$env:GODFORGE_API = 'http://localhost:5000'
node $gf init YOUR-PROJECT-UUID
node $gf scan
node $gf prepare assets/hero.png owner
git add .gitignore .godforge/assets.json
git commit -m "Protect the hero texture"
git push
node $gf status
node $gf hydrate
```

Prepare takes one file and optional visibility. A new file defaults to owner. Existing files retain their policy; change grants using the vault policy workflow. Use `remove path` to remove a reference from the working manifest. It retains local files, ignore rules, private storage and historical Git references. Use `rename old-path new-path` after moving the local file to retain its immutable reference. Commit the updated manifest and ignore rules together. For concurrent conflicting manifest edits resolve the version references explicitly before preparing or hydrating.

Already tracked files must be reviewed and removed from the Git index by their owner before preparation. Existing commits, fetched copies and previously downloaded bytes remain accessible to their holders. The CLI never rewrites history. Local ignore rules reduce accidental staging.

Direct pushes require an independently verified server gate for enforcement. GodForge installs that gate itself for repositories it hosts: a managed `pre-receive.d/godforge-protected-assets.sh` hook that inspects the full pushed object range and declines any push carrying raw protected asset bytes, including blobs that appear only in intermediate history or on a newly created branch. The gate is installed and read back before protection is enabled, so GodForge reports enforcement as verified only when the hook is physically present and executable on the Git server. External repositories do not have this guarantee and are treated as degraded.

Hydrate the selected commit after a clone, pull or checkout. The API must have access to that commit. Denied entries stay unresolved. The CLI checks the server-authorized checksum, uses temporary sibling files and protects unrelated files and local edits. Removed or newly inaccessible files from earlier checkouts remain on disk and should be reviewed locally. Asset names revealed by Godot source or by the manifest remain visible to repository readers. Upload failure leaves the manifest unchanged. An accepted upload can precede a failed local update or Git push; retry preparation and retain the immutable object.
