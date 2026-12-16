# Native Sync adapter fixtures

Generated from the pinned `nuxie-ios` signed publication admission fixture:

```sh
node scripts/generate-native-sync-fixtures.mjs --ios-source /absolute/pinned-nuxie-ios
node scripts/generate-native-sync-fixtures.mjs --ios-source /absolute/pinned-nuxie-ios --check
```

Each case delivers one `SyncPublished` catalog over the private loopback Sync
API server (`/v1/sync`, `/v1/published`, `/v1/spend`, `/v1/events`, `/v1/wait`):

- `accepted`: valid Ed25519-signed `nuxie.nux-publication.v1` manifest admitted under development trust roots; native Sync caches `published.tag`.
- `unsigned`, `tampered`, `substituted`: invalid publications dropped by native decode/Ed25519 verification; native Sync suppresses `published.tag` caching while keeping facts, spends, and gzipped event transport operational.
