// Pack the locally vendored QR tools, icon and license notices into one offline page.
import { readFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { Script } from 'node:vm';
const path = name => new URL('../' + name, import.meta.url);
const source = name => readFileSync(path(name),'utf8').replace(/^\uFEFF/,'');
const icon = 'data:image/png;base64,' + readFileSync(path('browser/icon.png')).toString('base64');
let page = source('browser/index.html').replaceAll('"icon.png"', '"' + icon + '"');
for (const name of ['vendor/qr.min.js', 'qr.js']) {
  const tag = '<script src="' + name + '"></script>';
  if (!page.includes(tag)) throw Error('Missing browser script: ' + name);
  page = page.replace(tag, () => '<script>' + source('browser/' + name).replace(/<\/script/gi, '<\\/script') + '</script>');
}
const markup = page.replace(/<script>[\s\S]*?<\/script>/g,'');
if (/<script[^>]+src=|(?:href|src)="(?!data:|#)/i.test(markup)) throw Error('Unexpected external reference');
for (const script of page.matchAll(/<script>([\s\S]*?)<\/script>/g)) new Script(script[1]);
const licenses = [source('LICENSE'),source('browser/vendor/THIRD-PARTY-NOTICES.txt')].join('\n\n');
page = page.replace('</body>', () => '<!--\n' + licenses.replaceAll('--','- -') + '\n-->\n</body>');
mkdirSync(path('release/'),{recursive:true});
writeFileSync(path('release/IPhoneBridge-Web.html'),page);
console.log('IPhoneBridge-Web.html',Buffer.byteLength(page),'bytes');
