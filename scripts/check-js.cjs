'use strict';

const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const extensionRoot = path.join(__dirname, '..', 'jable-chrome-extensions');

function walk(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).flatMap((entry) => {
    const absolute = path.join(directory, entry.name);
    return entry.isDirectory() ? walk(absolute) : [absolute];
  });
}

for (const file of walk(extensionRoot).filter((candidate) => candidate.endsWith('.js'))) {
  const source = fs.readFileSync(file, 'utf8');
  new vm.Script(source, { filename: file });
}

process.stdout.write('JavaScript syntax check passed.\n');
