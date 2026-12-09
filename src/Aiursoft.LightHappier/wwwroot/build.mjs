import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';
import vm from 'vm';

process.chdir(path.dirname(fileURLToPath(import.meta.url)));

const pkg = JSON.parse(fs.readFileSync('package.json', 'utf8'));
const keep = pkg.keep;

if (!keep || typeof keep !== 'object' || Object.keys(keep).length === 0) {
  console.error('ERROR: package.json is missing a non-empty "keep" section.');
  console.error('       Add "keep": { "pkg-name": "subdir" } to declare which files to keep from node_modules.');
  process.exit(1);
}

// 1. Stage kept files from node_modules into a temp directory
const staging = '.node_modules-keep';
fs.rmSync(staging, { recursive: true, force: true });

let count = 0;
for (const [pkgName, subdir] of Object.entries(keep)) {
  const src = path.resolve('node_modules', pkgName, subdir);
  const dest = path.join(staging, pkgName, subdir);

  if (!fs.existsSync(src)) {
    console.error(`ERROR: Source not found: ${src}`);
    console.error('       Did you run "npm install" first?');
    fs.rmSync(staging, { recursive: true, force: true });
    process.exit(1);
  }

  fs.mkdirSync(path.dirname(dest), { recursive: true });
  fs.cpSync(src, dest, { recursive: true });

  const files = fs.statSync(src).isDirectory()
    ? fs.readdirSync(src, { recursive: true }).filter(f => fs.statSync(path.join(src, f)).isFile()).length
    : 1;

  console.log(`  keep: ${pkgName}/${subdir}  (${files} files)`);
  count += files;
}

fs.rmSync('node_modules', { recursive: true, force: true });
fs.renameSync(staging, 'node_modules');

// 2. Bundle modular CSS (../Frontend/styles/*.css -> styles/lighthappier.min.css)
const frontendRoot = path.resolve('..', 'Frontend');
const stylesSrcDir = path.join(frontendRoot, 'styles');
const scriptsSrcDir = path.join(frontendRoot, 'scripts');

const cssFiles = fs.readdirSync(stylesSrcDir)
  .filter(f => f.endsWith('.css'))
  .sort();

if (cssFiles.length === 0) {
  console.error(`ERROR: No CSS source modules found in ${stylesSrcDir}`);
  process.exit(1);
}

const cssParts = cssFiles.map(file => {
  const raw = fs.readFileSync(path.join(stylesSrcDir, file), 'utf8');
  return raw.replace(/\/\*[\s\S]*?\*\//g, '').trim();
});
const cssOutPath = path.resolve('styles', 'lighthappier.min.css');
fs.mkdirSync(path.dirname(cssOutPath), { recursive: true });
fs.writeFileSync(cssOutPath, `${cssParts.join('\n\n')}\n`, 'utf8');

// 3. Bundle modular ES scripts (../Frontend/scripts/main.mjs -> scripts/lighthappier.min.js)
const importRe = /^[ \t]*import\s+(?:[^"';]+?)\s+from\s+["']([^"']+)["'];?[ \t]*$/gm;
const exportRe = /^([ \t]*)export\s+(?=(?:async\s+)?function\b|const\b|let\b|class\b)/gm;

const visited = new Set();
const visiting = new Set();
const orderedModules = [];

function visitModule(absFilePath, chain = []) {
  if (visited.has(absFilePath)) {
    return;
  }
  if (visiting.has(absFilePath)) {
    const cycle = [...chain, path.basename(absFilePath)].join(' -> ');
    throw new Error(`Circular ES module import detected: ${cycle}`);
  }
  if (!fs.existsSync(absFilePath)) {
    throw new Error(`Missing ES module import: ${absFilePath}`);
  }

  visiting.add(absFilePath);
  const source = fs.readFileSync(absFilePath, 'utf8');
  for (const match of source.matchAll(importRe)) {
    const spec = match[1];
    if (!spec.startsWith('.')) {
      throw new Error(`Unsupported bare import "${spec}" in ${path.basename(absFilePath)}`);
    }
    const depPath = path.resolve(path.dirname(absFilePath), spec);
    visitModule(depPath, [...chain, path.basename(absFilePath)]);
  }
  visiting.delete(absFilePath);
  visited.add(absFilePath);

  const transformed = source
    .replace(importRe, '')
    .replace(exportRe, '$1')
    .trim();

  orderedModules.push({
    name: path.basename(absFilePath),
    body: transformed
  });
}

const entryModule = path.join(scriptsSrcDir, 'main.mjs');
visitModule(entryModule);

const allScriptFiles = fs.readdirSync(scriptsSrcDir).filter(f => f.endsWith('.mjs'));
for (const scriptFile of allScriptFiles) {
  const full = path.join(scriptsSrcDir, scriptFile);
  if (!visited.has(full)) {
    console.error(`ERROR: Unreachable ES module in Frontend/scripts: ${scriptFile}`);
    process.exit(1);
  }
}

const jsBundle = [
  '(() => {',
  '"use strict";',
  ...orderedModules.map(m => `// --- ${m.name} ---\n${m.body}`),
  '})();',
  ''
].join('\n\n');

// Compile-check the bundled script with V8 so syntax or duplicate-declaration errors fail the build immediately
new vm.Script(jsBundle, { filename: 'lighthappier.min.js' });

const jsOutPath = path.resolve('scripts', 'lighthappier.min.js');
fs.mkdirSync(path.dirname(jsOutPath), { recursive: true });
fs.writeFileSync(jsOutPath, jsBundle, 'utf8');

console.log(`  bundle: styles/lighthappier.min.css (${cssFiles.length} modules, ${(Buffer.byteLength(cssParts.join('\n\n')) / 1024).toFixed(1)} KB)`);
console.log(`  bundle: scripts/lighthappier.min.js (${orderedModules.length} modules, ${(Buffer.byteLength(jsBundle) / 1024).toFixed(1)} KB)`);
console.log(`Build complete — node_modules slimmed to ${count} file(s).`);
