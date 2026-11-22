// Genera una hoja pequeña con los iconos realmente usados por las vistas y el JavaScript del sitio.
const fs = require('node:fs/promises');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { createHash } = require('node:crypto');

const root = path.resolve(__dirname, '../..');
const webRoot = path.join(root, 'src', 'Bisuteria.Web');
const vendorCssPath = path.join(webRoot, 'wwwroot', 'lib', 'bootstrap-icons', 'bootstrap-icons.min.css');
const outputPath = path.join(webRoot, 'wwwroot', 'css', 'bootstrap-icons-subset.css');
const iconPattern = /\bbi-[a-z0-9-]+\b/g;
const iconRulePattern = /\.bi-([a-z0-9-]+)::before\{content:"\\(f[0-9a-f]+)"\}/g;

async function readSourceFiles(directory) {
  try {
    const entries = await fs.readdir(directory, { withFileTypes: true });
    const nested = await Promise.all(entries.map(async entry => {
      const filename = path.join(directory, entry.name);
      if (entry.isDirectory()) return readSourceFiles(filename);
      return /\.(cs|cshtml|js)$/i.test(entry.name) ? [filename] : [];
    }));
    return nested.flat();
  } catch (error) {
    if (error.code === 'ENOENT') return [];
    throw error;
  }
}

async function main() {
  const sourceDirectories = [
    path.join(webRoot, 'Views'),
    path.join(webRoot, 'Areas'),
    path.join(webRoot, 'Controllers'),
    path.join(webRoot, 'wwwroot', 'js')
  ];
  const sourceFiles = (await Promise.all(sourceDirectories.map(readSourceFiles))).flat();
  const usedIcons = new Set();
  for (const filename of sourceFiles) {
    const source = await fs.readFile(filename, 'utf8');
    for (const match of source.matchAll(iconPattern)) usedIcons.add(match[0]);
  }

  const vendorCss = await fs.readFile(vendorCssPath, 'utf8');
  const iconCodes = new Map();
  for (const match of vendorCss.matchAll(iconRulePattern)) iconCodes.set(`bi-${match[1]}`, match[2]);
  const missing = [...usedIcons].filter(name => !iconCodes.has(name)).sort();
  if (missing.length) throw new Error(`Bootstrap Icons no reconoce: ${missing.join(', ')}`);

  const fontDirectory = path.join(webRoot, 'wwwroot', 'fonts');
  const fontOutput = path.join(fontDirectory, 'bootstrap-icons-subset.woff2');
  const vendorFont = path.join(webRoot, 'wwwroot', 'lib', 'bootstrap-icons', 'fonts', 'bootstrap-icons.woff2');
  await fs.mkdir(fontDirectory, { recursive: true });
  const python = process.env.FONTTOOLS_PYTHON || 'python';
  const codes = [...usedIcons].map(name => iconCodes.get(name));
  const subset = spawnSync(python, ['-m', 'fontTools.subset', vendorFont,
    `--unicodes=${codes.join(',')}`, '--flavor=woff2', `--output-file=${fontOutput}`, '--no-recalc-timestamp'], { encoding: 'utf8' });
  if (subset.status !== 0) throw new Error('Instala las herramientas opcionales de requirements-fonts.txt y configura FONTTOOLS_PYTHON. ' + (subset.stderr || subset.error?.message || ''));
  const fontBytes = await fs.readFile(fontOutput);
  const hash = createHash('sha256').update(fontBytes).digest('hex').slice(0, 32);
  const verified = spawnSync(python, ['-c',
    'import sys; from fontTools.ttLib import TTFont; codes={int(x,16) for x in sys.argv[2].split(",")}; font=TTFont(sys.argv[1]); assert codes <= set(font.getBestCmap()), "Faltan glifos"', fontOutput, codes.join(',')], { encoding: 'utf8' });
  if (verified.status !== 0) throw new Error('El subconjunto no contiene todos los glifos: ' + verified.stderr);
  const output = [
    '/*! Bootstrap Icons v1.11.3; subconjunto de iconos usados por Bisutería Danns. MIT: https://github.com/twbs/icons/blob/v1.11.3/LICENSE */',
    `@font-face{font-display:swap;font-family:bootstrap-icons;font-style:normal;font-weight:400;src:url("../fonts/bootstrap-icons-subset.woff2?${hash}") format("woff2")}`,
    '.bi::before,[class*=" bi-"]::before,[class^=bi-]::before{display:inline-block;font-family:bootstrap-icons!important;font-style:normal;font-weight:400!important;font-variant:normal;text-transform:none;line-height:1;vertical-align:-.125em;-webkit-font-smoothing:antialiased;-moz-osx-font-smoothing:grayscale}',
    ...[...usedIcons].sort().map(name => `.${name}::before{content:"\\${iconCodes.get(name)}"}`)
  ].join('');

  await fs.writeFile(outputPath, `${output}\n`, 'utf8');
  const outputBytes = Buffer.byteLength(output);
  console.log(JSON.stringify({ iconCount: usedIcons.size, stylesheetBytes: outputBytes, vendorStylesheetBytes: Buffer.byteLength(vendorCss), fontBytes: fontBytes.length, vendorFontBytes: (await fs.stat(vendorFont)).size }, null, 2));
}

main().catch(error => { console.error(error); process.exitCode = 1; });
