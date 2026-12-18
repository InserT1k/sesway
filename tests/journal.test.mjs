import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const web = 'src/Sesway.App/web/';
const read = name => JSON.parse(readFileSync(web + name + '.json'));
const controller = readFileSync('src/Sesway.App/Controller.cs','utf8');
const journal = readFileSync(web + 'journal.js','utf8');

// Every operation the app writes to events.jsonl needs a readable sentence in the log window.
function auditedOperations() {
  const list = controller.match(/bool audit = op is ([^;]+);/)[1];
  const names = new Set([...list.matchAll(/"(\w+)"/g)].map(match => match[1]));
  for (const [,name] of controller.matchAll(/await Log\("(\w+)"/g)) names.add(name);
  names.add('disconnect');
  names.delete('rdpCertificate');
  return [...names].sort();
}

test('every logged operation has a sentence in both languages', () => {
  for (const language of ['uk','en']) {
    const strings = read(language);
    const missing = auditedOperations().filter(op => !strings['event.' + op + '.ok'] || !strings['event.' + op + '.fail']);
    assert.deepEqual(missing,[],language);
    for (const key of ['event.rdpCertificate.trusted','event.rdpCertificate.changed','event.connect.closed','event.check.ok','event.check.fail'])
      assert.ok(strings[key],language + ' ' + key);
  }
});

test('every logged operation belongs to a filter group', () => {
  const grouped = new Set([...journal.match(/const groups = \{([\s\S]+?)\n\};/)[1].matchAll(/'(\w+)'/g)].map(match => match[1]));
  assert.deepEqual(auditedOperations().filter(op => !grouped.has(op)),[]);
});

test('network checks written to the log have filter group and names', () => {
  const strings = read('uk');
  for (const check of ['dns','tcp','tls','ping','trace','shaText','shaFile','compare','compareFiles']) {
    assert.match(journal,new RegExp("'" + check + "'"));
    assert.ok(strings[check],check);
  }
});
