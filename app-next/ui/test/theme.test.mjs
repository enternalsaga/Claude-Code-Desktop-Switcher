// Run by "npm test": every colour of the page is a token, and the tokens read well in both themes (UI-17).
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { test } from 'node:test';

const src = new URL('../src/', import.meta.url);
const sheets = readdirSync(src, { recursive: true }).map((f) => f.replaceAll('\\', '/')).filter((f) => f.endsWith('.css'));
const read = (file) => readFileSync(new URL(file, src), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

test('only tokens.css holds colours', () => {
  const literal = /#[0-9a-f]{3,8}\b(?![\w-])|rgba?\(|hsla?\(|[:,( ](white|black)\b/i;
  const found = sheets
    .filter((f) => f !== 'styles/tokens.css')
    .flatMap((f) => read(f).split('\n').filter((line) => literal.test(line.replace(/#[a-z][\w-]*(?=[ .:{>,])/gi, ''))).map((line) => `${f}: ${line.slice(0, 60)}`));
  assert.deepEqual(found, []);
});

// a later color-scheme would pin the page to one theme, whatever tokens.css says
test('only tokens.css sets the color scheme', () => {
  assert.deepEqual(sheets.filter((f) => f !== 'styles/tokens.css' && /color-scheme\s*:/.test(read(f))), []);
});

// name -> [light, dark]
const tokens = Object.fromEntries(
  [...read('styles/tokens.css').matchAll(/--([\w-]+):light-dark\((#[0-9a-f]{6}),\s*(#[0-9a-f]{6})\)/gi)].map(([, name, light, dark]) => [name, [light, dark]]),
);

const luminance = (hex) => {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
const ratio = (a, b) => {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
};

// [text, backgrounds it stands on]
const text = [
  ['ink', ['bg', 'panel', 'sel', 'hover', 'chrome', 'band', 'row-hover', 'merge-bg', 'notice', 'staged', 'done-bg']],
  ['muted', ['bg', 'panel', 'chrome']],
  // a dimmed row can be hovered or selected
  ['faint', ['panel', 'row-hover', 'sel']],
  // the label inside a quota bar stands on its track and on both fills
  ['ink', ['track', 'quota', 'quota-hi']],
  ['on-accent', ['accent-fill', 'accent-hover']],
  ['staged-ink', ['staged', 'panel']],
  ['ok-ink', ['done-bg']],
  ['err-ink', ['err-bg']],
  ['warn', ['panel', 'bg']],
  ['err', ['panel']],
  ['info', ['panel']],
  ['run', ['panel']],
];

for (const [theme, i] of [['light', 0], ['dark', 1]]) {
  test(`${theme}: text reaches 4.5:1, the focus ring and the dots 3:1, lines show`, () => {
    const colour = (name) => {
      assert.ok(tokens[name], `no token --${name}`);
      return tokens[name][i];
    };
    const low = [];
    const need = (a, b, least) => {
      const got = ratio(colour(a), colour(b));
      if (got < least) low.push(`${a} on ${b}: ${got.toFixed(2)} < ${least}`);
      if (process.env.CONTRAST) console.log(`${theme} ${a} on ${b}: ${got.toFixed(2)}`);
    };
    for (const [ink, backs] of text) for (const back of backs) need(ink, back, 4.5);
    // the focus ring is --accent in light, where the owner's colour gives 3.1 on white
    for (const back of ['bg', 'panel']) need('accent', back, 3);
    need('bar', 'panel', 3);
    need('line', 'panel', 1.3);
    need('ctl', 'panel', 1.6);
    assert.deepEqual(low, []);
  });
}
