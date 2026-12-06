#!/usr/bin/env bash
# Writes winget manifests for a published GitHub release into artifacts/winget/<version>/.
# Usage: scripts/winget-manifest.sh v0.3.0
#
# It downloads the release's .sha256 file to fill in the hash; it does not submit anything.
# Submitting means a pull request to microsoft/winget-pkgs (for example with `wingetcreate
# submit artifacts/winget/<version>`), which needs a public repo and release: see the open
# questions in docs/ROADMAP.md.
set -euo pipefail
cd "$(dirname "$0")/.."

tag="${1:?usage: scripts/winget-manifest.sh vX.Y.Z}"
[[ "$tag" == v* ]] || { echo "tag must start with v" >&2; exit 1; }
version="${tag#v}"
repo="${WINGET_REPO:-pwgreco/harvest-this}"
id="${WINGET_ID:-pwgreco.HarvestThis}"
zip="harvest-this-$tag-win-x64.zip"
url="https://github.com/$repo/releases/download/$tag/$zip"

sha="$(curl -fsSL "$url.sha256" | awk '{print toupper($1)}')"
[[ "$sha" =~ ^[0-9A-F]{64}$ ]] || { echo "could not read a SHA-256 from $url.sha256" >&2; exit 1; }

out="artifacts/winget/$version"
mkdir -p "$out"
schema="1.9.0"

cat > "$out/$id.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.version.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $schema
EOF

cat > "$out/$id.installer.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.installer.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $version
InstallerType: zip
NestedInstallerType: portable
NestedInstallerFiles:
  - RelativeFilePath: HarvestThis.exe
    PortableCommandAlias: harvest-this
Dependencies:
  PackageDependencies:
    - PackageIdentifier: Microsoft.EdgeWebView2Runtime
Installers:
  - Architecture: x64
    InstallerUrl: $url
    InstallerSha256: $sha
ManifestType: installer
ManifestVersion: $schema
EOF

cat > "$out/$id.locale.en-US.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.defaultLocale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $version
PackageLocale: en-US
Publisher: pwgreco
PublisherUrl: https://github.com/${repo%%/*}
PackageName: harvest-this
PackageUrl: https://github.com/$repo
License: AGPL-3.0-or-later
LicenseUrl: https://github.com/$repo/blob/$tag/LICENSE
ShortDescription: Tray app that fills tracker profiles with decoy activity, to protect your privacy.
Description: |-
  harvest-this runs in the Windows system tray and generates plausible decoy activity
  (searches, page views, tracker cookies, DNS lookups) behind rotating synthetic personas,
  in isolated browser profiles, so profiles built from this machine become noisy and
  unreliable. It never clicks ads, logs in or touches your real browser profile, and it
  collects nothing.
Tags:
  - privacy
  - tracking
  - obfuscation
  - tray
ReleaseNotesUrl: https://github.com/$repo/releases/tag/$tag
ManifestType: defaultLocale
ManifestVersion: $schema
EOF

echo "Wrote $out:"
ls "$out"
