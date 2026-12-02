import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import mjml2html from 'mjml';
import { templateNames } from './template-pairs.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const templates = join(root, 'src/Modules/Notifications/Templates');
const sources = join(templates, 'Mjml');

// Only top-level MJML files are templates. Mjml/partials/ contains include-only layout fragments.
// A new template must start with all three named files (the generated HTML may initially be empty).
const namesFor = (directory, extension) => readdirSync(directory, { withFileTypes: true })
  .filter(entry => entry.isFile() && entry.name.endsWith(extension))
  .map(entry => entry.name.slice(0, -extension.length)).sort();

const sets = new Map([
  ['mjml', namesFor(sources, '.mjml')],
  ['html.liquid', namesFor(templates, '.html.liquid')],
  ['txt.liquid', namesFor(templates, '.txt.liquid')],
]);
const names = templateNames(sets);

// Compile everything before writing, so validation failure cannot leave half-updated output.
const compiled = await Promise.all(names.map(async name => {
  const input = join(sources, `${name}.mjml`);
  const { html, errors } = await mjml2html(readFileSync(input, 'utf8'), {
    filePath: input,
    ignoreIncludes: false,
    includePath: sources,
    validationLevel: 'strict',
    keepComments: false,
    beautify: false,
    minify: false,
  });
  if (errors.length) throw new Error(`Invalid MJML template: ${name}`);
  if (html.includes(root) || html.includes(sources) || /file:\/\/|[A-Z]:\\|\/Users\/|\/home\//i.test(html)) {
    throw new Error(`Generated HTML contains a filesystem path: ${name}`);
  }
  return [name, html.replace(/\r\n?/g, '\n')];
}));
for (const [name, html] of compiled) {
  writeFileSync(join(templates, `${name}.html.liquid`), html, 'utf8');
  console.log(`Compiled ${name}`);
}
