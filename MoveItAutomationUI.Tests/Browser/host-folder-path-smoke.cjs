'use strict';
// Execute production helpers; the same explicit cases run in xUnit on Windows.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const context = { window: {}, document: { querySelector: () => null } };
vm.runInNewContext(read('wwwroot/js/shared/host-browser.js'), context);
const normalize = context.window.MauiHostFolderPath.normalize;
const cases = JSON.parse(read('MoveItAutomationUI.Tests/MoveIt/Fixtures/HostFolderPathCases.json'));
for (const item of cases) {
    assert.equal(normalize(item.type, item.input, item.collapse), item.expected, JSON.stringify(item));
    assert.equal(normalize(item.type, item.expected, item.collapse), item.expected, 'idempotent ' + JSON.stringify(item));
}

const editor = read('wwwroot/js/editors/traditional-task-editor.js');
vm.runInNewContext(editor.slice(editor.indexOf('        function normalizeEditorFolderPath('), editor.indexOf('        async function loadFolderBrowser(')), context);
context.folderBrowserTarget = { typeCode: 'Share' };
assert.equal(context.normalizeEditorFolderPath('/incoming/child'), '\\incoming\\child');
assert.equal(context.normalizeEditorFolderPath('/'), '\\');
assert.equal(context.normalizeEditorFolderPath('[Replace("a/b","c\\d")]/child'), '\\[Replace("a/b","c\\d")]\\child');
context.folderBrowserTarget.typeCode = 'FileSystem';
assert.equal(context.normalizeEditorFolderPath('C:/incoming/child'), 'C:\\incoming\\child');
assert.equal(context.normalizeEditorFolderPath('C:\\'), 'C:\\');
for (const typeCode of ['FTP', 'SSHFTP', 'siLock', 'S3', 'AzureBlob', 'SharePoint', 'GoogleStorage']) {
    context.folderBrowserTarget.typeCode = typeCode;
    assert.equal(context.normalizeEditorFolderPath('\\incoming\\child'), '/incoming/child');
}

const quick = read('wwwroot/js/quick-transfer.js');
Object.assign(context, {
    sourceHost: { value: '42', selectedOptions: [{ dataset: { hostType: 'Share' } }] },
    destinationHost: { value: '43', selectedOptions: [{ dataset: { hostType: 'SSHFTP' } }] },
    sourcePath: { value: '/in/daily' }, destinationPath: { value: '\\out\\daily' },
    sourceFile: { value: 'literal\\filename.txt' }, destinationFile: { value: '[OrigName]' },
    sourceRoot: { name: 'bucket\\literal' }, destinationRoot: { name: 'Docs\\literal', id: 'root-id' },
    deleteSourceAfterSuccess: null, currentMode: () => 'none', pgpKey: null, overwriteExisting: null,
    deleteTemp: null, confirmationCheckbox: null, confirmationRecipients: null, transferToken: 'prepared-token'
});
vm.runInNewContext(quick.slice(quick.indexOf('    function buildRequest('), quick.indexOf('    function validateClient(')), context);
assert.equal(context.sourcePath.value, '/in/daily', 'typing is not rewritten before request creation');
const request = context.buildRequest();
assert.equal(request.sourcePath, '\\in\\daily');
assert.equal(request.destinationPath, '/out/daily');
assert.equal(context.sourcePath.value, request.sourcePath, 'prepared request and controls agree');
assert.equal(context.destinationPath.value, request.destinationPath);
assert.equal(request.sourceFileSpec, 'literal\\filename.txt', 'filename remains literal');
assert.equal(request.destinationFileName, '[OrigName]');
assert.equal(request.sourceRootName, 'bucket\\literal');
assert.equal(request.destinationRootName, 'Docs\\literal');
assert.equal(request.destinationRootId, 'root-id');
assert.equal(request.transferToken, 'prepared-token');
assert.equal(JSON.stringify(context.buildRequest()), JSON.stringify(request), 'repeat preparation has stable input');
console.log(`PASS ${cases.length} shared Folder cases, macro/root preservation, editor navigation and Quick Transfer serialization.`);
