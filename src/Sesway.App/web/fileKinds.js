// What a double click on a remote file does, by its name:
//   text    opens in the editor (it still checks the contents)
//   view    a picture, document or media file for the system's app; same list as SafeName.Openable in C#
//   archive and binary download
const view = 'png jpg jpeg gif webp bmp tif tiff pdf mp3 ogg wav flac mp4 mkv webm avi mov docx xlsx pptx odt ods odp';
const archive = 'zip gz tgz tar bz2 tbz2 xz txz zst lz4 7z rar cab jar war ear apk deb rpm whl egg nupkg snap iso img vhd vhdx vmdk qcow2';
const binary = 'exe dll msi so dylib bin o a obj lib class pyc pyo wasm node db sqlite sqlite3 mdb ico icns heic psd ttf otf woff woff2 ' +
  'doc xls ppt docm xlsm pptm m4a m4v wma wmv p12 pfx jks keystore mo dat pcap core dmg pkg appimage';
const kinds = new Map([['view',view],['archive',archive],['binary',binary]]
  .flatMap(([kind,list]) => list.split(' ').map(extension => [extension,kind])));

// Same limit as RemoteFiles.EditLimit in C#.
export const EDIT_LIMIT = 10*1024*1024;

const extension = name => /[^.].*\.([^.]+)$/.exec(name)?.[1].toLowerCase() ?? '';
export function fileKind(name) {
  // libssl.so.3 is a library, too.
  if (/\.so(\.\d+)+$/i.test(name)) return 'binary';
  return kinds.get(extension(name)) || 'text';
}

const code = /^(sh|bash|zsh|ps1|py|js|mjs|cjs|ts|php|rb|pl|go|rs|c|h|cpp|cs|java|lua|sql|html?|css|vue|jsx|tsx)$/;
const settings = /^(conf|cfg|ini|ya?ml|toml|json|env|properties|xml|service|timer)$/;
export function fileGlyph(file) {
  if (file.link) return 'Link';
  if (file.directory) return 'Folder';
  const ending = extension(file.name);
  const kind = fileKind(file.name);
  if (kind === 'archive') return 'FileArchive';
  if (kind === 'binary') return 'FileDigit';
  if (kind === 'view') return /^(png|jpe?g|gif|webp|bmp|tiff?)$/.test(ending) ? 'FileImage' : 'File';
  return code.test(ending) ? 'FileCode' : settings.test(ending) ? 'FileCog' : 'FileText';
}
