import test from 'node:test';
import assert from 'node:assert/strict';
import { syntaxTree } from '@codemirror/language';
import { EditorState,options,highlightPrompt } from '../scripts/editor-lib.mjs';

test('CM6 parses every selectable syntax offline', () => {
  for (const mode of ['shell','powershell','application/json','yaml','properties','toml','nginx','dockerfile',
    'javascript','text/typescript','python','sql','xml','htmlmixed','css','text/x-csharp','text/x-c++src',
    'text/x-java','go','rust','ruby','perl','markdown','diff']) {
    const state = EditorState.create({doc:'hello\n',extensions:options(mode,{tab:4,numbers:true})});
    assert.equal(syntaxTree(state).length,state.doc.length,mode);
    assert.equal(state.tabSize,4);
  }
});

test('Shell and PowerShell highlighting preserve prompt bytes', () => {
  for (const windows of [true,false]) {
    const parts = [];
    highlightPrompt('echo "ok" # message',windows,(text,style) => parts.push({text,style}));
    assert.equal(parts.map(p => p.text).join(''),'echo "ok" # message');
    assert.ok(parts.some(p => p.style === 'string'));
    assert.ok(parts.some(p => p.style === 'comment'));
  }
});
