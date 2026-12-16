import { createHash } from 'node:crypto';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const pins = JSON.parse(await readFile(join(root, 'NATIVE-PINS.json')));
const args = process.argv.slice(2);
let sourceCheckout;
let check = false;
for (let index = 0; index < args.length; index++) {
  const argument = args[index];
  if (argument === '--check' && !check) { check = true; }
  else if (argument === '--ios-source' && sourceCheckout === undefined && args[index + 1] && !args[index + 1].startsWith('--')) { sourceCheckout = args[++index]; }
  else { throw new Error('Use --ios-source <checkout> and/or --check once each'); }
}
const native = resolve(sourceCheckout ?? join(root, '.native/ios'));
const revision = pins.ios.revision;
execFileSync('git', ['-C', native, 'cat-file', '-e', `${revision}^{commit}`]);
const source = 'fixtures/signing/published-experience-admission.json';
const sourceBytes = execFileSync('git', ['-C', native, 'show', `${revision}:${source}`]);
const outputRoot = join(root, 'Native~/iOS/Tests/NuxieUnityBridgeTests/native-sync');
await mkdir(outputRoot, { recursive: true });

async function save(name, bytes) {
  const path = join(outputRoot, name);
  if (check) {
    if (!Buffer.from(await readFile(path)).equals(Buffer.from(bytes))) throw new Error('Fixture differs: ' + name);
  } else {
    await writeFile(path, bytes);
  }
}

const sha = data => createHash('sha256').update(data).digest('hex');
const golden = JSON.parse(sourceBytes);
const byName = new Map(golden.cases.map(item => [item.name, item]));

const selected = [
  { name: 'accepted', sourceCase: 'valid_signed_entry', admitted: true, tag: 'pub-sync-accepted-v1' },
  { name: 'unsigned', sourceCase: 'unsigned_entry_rejected_at_wire_decode', admitted: false, tag: 'pub-sync-unsigned-v1' },
  { name: 'tampered', sourceCase: 'tampered_manifest_bytes_rejected', admitted: false, tag: 'pub-sync-tampered-v1' },
  { name: 'substituted', sourceCase: 'cross_experience_substitution_rejected', admitted: false, tag: 'pub-sync-substituted-v1' },
];

const manifest = {
  nativeIOSRevision: pins.ios.revision,
  nativeAndroidRevision: pins.android.revision,
  sourceRepository: pins.ios.repository,
  source,
  sourceSha256: sha(sourceBytes),
  countedEvent: 'wrapper_sync_counted_probe',
  edgeEvent: 'wrapper_sync_edge_probe',
  probeProperties: { probeNumber: 42, probeText: 'native-sync-wrapper', probeBoolean: true },
  initialBalance: 10,
  cases: [],
};

for (const item of selected) {
  const goldenCase = byName.get(item.sourceCase);
  if (!goldenCase) throw new Error('Missing native signing fixture case: ' + item.sourceCase);
  if (Boolean(goldenCase.expectAdmittedUnderDevelopment) !== item.admitted) {
    throw new Error('Unexpected native admission verdict for ' + item.sourceCase);
  }
  const published = {
    tag: item.tag,
    experiences: [goldenCase.entry],
    counted_events: [manifest.countedEvent],
    asset_base_url: 'https://wrapper-sync.nuxie.test/',
  };
  const output = Buffer.from(JSON.stringify(published, null, 2) + '\n');
  await save(item.name + '.json', output);
  manifest.cases.push({
    name: item.name,
    sourceCase: item.sourceCase,
    tag: item.tag,
    admitted: item.admitted,
    file: item.name + '.json',
    sha256: sha(output),
  });
}

await save('manifest.json', Buffer.from(JSON.stringify(manifest, null, 2) + '\n'));
await save('README.md', Buffer.from(`# Native Sync adapter fixtures

Generated from the pinned \`nuxie-ios\` signed publication admission fixture:

\`\`\`sh
node scripts/generate-native-sync-fixtures.mjs --ios-source /absolute/pinned-nuxie-ios
node scripts/generate-native-sync-fixtures.mjs --ios-source /absolute/pinned-nuxie-ios --check
\`\`\`

Each case delivers one \`SyncPublished\` catalog over the private loopback Sync
API server (\`/v1/sync\`, \`/v1/published\`, \`/v1/spend\`, \`/v1/events\`, \`/v1/wait\`):

- \`accepted\`: valid Ed25519-signed \`nuxie.nux-publication.v1\` manifest admitted under development trust roots; native Sync caches \`published.tag\`.
- \`unsigned\`, \`tampered\`, \`substituted\`: invalid publications dropped by native decode/Ed25519 verification; native Sync suppresses \`published.tag\` caching while keeping facts, spends, and gzipped event transport operational.
`));
console.log('Native sync fixtures ' + (check ? 'match' : 'generated') + ' ' + revision);
