// Bundled at build time. No dynamic imports or requests from the editor.
import { EditorView, keymap, lineNumbers, highlightSpecialChars } from '@codemirror/view';
import { EditorState, Compartment } from '@codemirror/state';
import { defaultKeymap, history, historyKeymap, undo, redo, indentLess, indentMore, insertTab, toggleComment, isolateHistory } from '@codemirror/commands';
import { HighlightStyle, StreamLanguage, StringStream, syntaxHighlighting, indentUnit, bracketMatching } from '@codemirror/language';
import { tags as t } from '@lezer/highlight';
import { closeBrackets, closeBracketsKeymap } from '@codemirror/autocomplete';
import { SearchQuery } from '@codemirror/search';
import { json } from '@codemirror/lang-json';
import { yaml } from '@codemirror/lang-yaml';
import { markdown } from '@codemirror/lang-markdown';
import { javascript } from '@codemirror/lang-javascript';
import { sql } from '@codemirror/lang-sql';
import { xml } from '@codemirror/lang-xml';
import { css } from '@codemirror/lang-css';
import { html } from '@codemirror/lang-html';
import { shell } from '@codemirror/legacy-modes/mode/shell';
import { powerShell } from '@codemirror/legacy-modes/mode/powershell';
import { properties } from '@codemirror/legacy-modes/mode/properties';
import { nginx } from '@codemirror/legacy-modes/mode/nginx';
import { toml } from '@codemirror/legacy-modes/mode/toml';
import { dockerFile } from '@codemirror/legacy-modes/mode/dockerfile';
import { cpp, java, csharp } from '@codemirror/legacy-modes/mode/clike';
import { python } from '@codemirror/legacy-modes/mode/python';
import { go } from '@codemirror/legacy-modes/mode/go';
import { rust } from '@codemirror/legacy-modes/mode/rust';
import { perl } from '@codemirror/legacy-modes/mode/perl';
import { ruby } from '@codemirror/legacy-modes/mode/ruby';
import { diff } from '@codemirror/legacy-modes/mode/diff';

export { EditorView, EditorState, Compartment, SearchQuery, undo, redo, isolateHistory };

const languages = new Map(Object.entries({
  'application/json':json(), 'text/typescript':javascript({typescript:true}),
  javascript:javascript(), xml:xml(), htmlmixed:html(), yaml:yaml(), css:css(), sql:sql(), markdown:markdown()
}));
for (const [name,parser] of Object.entries({
  shell,powershell:powerShell,properties,nginx,toml,dockerfile:dockerFile,python,go,rust,perl,ruby,diff,
  'text/x-csharp':csharp,'text/x-c++src':cpp,'text/x-java':java
})) languages.set(name,StreamLanguage.define(parser));

const highlight = syntaxHighlighting(HighlightStyle.define([
  { tag:[t.keyword,t.bool,t.null,t.tagName,t.heading,t.standard(t.variableName)],class:'cm-keyword' },
  { tag:[t.propertyName,t.definition(t.propertyName)],class:'cm-property' },
  { tag:[t.string,t.special(t.string),t.regexp,t.quote],class:'cm-string' },
  { tag:[t.number,t.attributeName,t.meta,t.typeName],class:'cm-number' },
  { tag:t.comment,class:'cm-comment' },
  { tag:[t.invalid,t.deleted,t.operator],class:'cm-error' }
]));

export function options(mode,prefs) {
  const size = [2,4,8].includes(prefs.tab) ? prefs.tab : 2;
  return [languages.get(mode) || [],EditorState.tabSize.of(size),
    indentUnit.of(prefs.spaces ? ' '.repeat(size) : '\t'),
    prefs.wrap ? EditorView.lineWrapping : [],prefs.numbers ? lineNumbers() : [],
    prefs.brackets ? [closeBrackets(),keymap.of(closeBracketsKeymap)] : []];
}

export function base(title,keys) {
  return [history(),bracketMatching(),highlightSpecialChars(),highlight,
    EditorView.contentAttributes.of({'aria-label':title,spellcheck:'false',autocorrect:'off',autocapitalize:'off'}),
    EditorView.domEventHandlers({drop(event) { event.preventDefault(); return true; }}),
    keymap.of([
      ...Object.entries(keys).map(([key,handler]) => ({key,run:() => { handler(); return true; }})),
      {key:'Mod-/',run:toggleComment},
      {key:'Tab',shift:indentLess,run:view => {
        const {state} = view;
        if (state.readOnly) return true;
        const selection = state.selection.main;
        if (!selection.empty) return indentMore(view);
        if (state.facet(indentUnit) === '\t') return insertTab(view);
        const column = selection.head-state.doc.lineAt(selection.head).from;
        view.dispatch(state.replaceSelection(' '.repeat(state.tabSize-column%state.tabSize)),{userEvent:'input'});
        return true;
      }},
      ...defaultKeymap,...historyKeymap
    ])];
}

// Only tokenize text already echoed by the PTY. Do not reuse editor state or history.
export function highlightPrompt(command,windows,accept) {
  const parser = windows ? powerShell : shell;
  const stream = new StringStream(command,4,4);
  const state = parser.startState(4);
  while (!stream.eol()) {
    stream.start = stream.pos;
    const style = parser.token(stream,state);
    if (stream.pos <= stream.start) return;
    accept(stream.current(),style);
  }
}
