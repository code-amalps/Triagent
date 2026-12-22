import { readdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

const generatedRoot = join(process.cwd(), 'src', 'app', 'core', 'api', 'generated');

async function normalize(directory) {
  for (const entry of await readdir(directory, { withFileTypes: true })) {
    const path = join(directory, entry.name);
    if (entry.isDirectory()) {
      await normalize(path);
    } else if (entry.isFile() && entry.name.endsWith('.ts')) {
      const contents = await readFile(path, 'utf8');
      await writeFile(path, `${contents.replace(/[\r\n]+$/, '')}\n`, 'utf8');
    }
  }
}

await normalize(generatedRoot);
for (const name of ['create-connector-request.ts', 'update-connector-request.ts']) {
  const path = join(generatedRoot, 'models', name);
  const contents = await readFile(path, 'utf8');
  await writeFile(path, contents.replace('credentials?: any;', 'credentials?: unknown;'), 'utf8');
}
