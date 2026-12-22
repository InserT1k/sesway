import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileKind,fileGlyph,EDIT_LIMIT } from '../src/Sesway.App/web/fileKinds.js';

test('a double click never sends an archive or a program to the editor', () => {
  for (const name of ['backup.zip','site.tar.gz','DUMP.SQL.GZ','setup.exe','libssl.so.3','app.jar','data.sqlite3'])
    assert.ok(['archive','binary'].includes(fileKind(name)),name);
  for (const name of ['nginx.conf','.env','.bashrc','Dockerfile','app.log','syslog.1','docker-compose.yml','README','.zip','archive.zip.txt'])
    assert.equal(fileKind(name),'text',name);
});
test('files for the system app match the list the host allows', () => {
  const source = readFileSync('src/Sesway.Core/SafeName.cs','utf8');
  const allowed = [...source.matchAll(/"\.([a-z0-9]+)"/g)].map(match => match[1]);
  assert.ok(allowed.length > 10);
  for (const extension of allowed) assert.equal(fileKind('a.'+extension),'view',extension);
  for (const extension of ['html','svg','docm','lnk','bat','desktop','sh']) assert.notEqual(fileKind('a.'+extension),'view',extension);
});
test('the editor limit is the same on both sides', () => {
  const source = readFileSync('src/Sesway.Ssh/RemoteDocument.cs','utf8');
  const [,mib] = /EditLimit = (\d+) \* 1024 \* 1024/.exec(source);
  assert.equal(EDIT_LIMIT,Number(mib)*1024*1024);
});
test('icons follow the kind', () => {
  assert.equal(fileGlyph({ name:'a',directory:true }),'Folder');
  assert.equal(fileGlyph({ name:'a.zip' }),'FileArchive');
  assert.equal(fileGlyph({ name:'a',link:true,directory:true }),'Link');
});
