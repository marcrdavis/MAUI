'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const root=path.resolve(__dirname,'../..'),read=file=>fs.readFileSync(path.join(root,file),'utf8');
const c={window:{}};vm.runInNewContext(read('wwwroot/js/shared/json-search.js'),c);vm.runInNewContext(read('wwwroot/js/editors/task-json-model.js'),c);const m=c.window.MauiTaskJsonModel;
const doc=JSON.parse('{"ID":"900","Info":{"Description":" A ","Null":null},"Schedules":{"Schedule":[{"OnlyUntilFirstSuccess":0},{"OnlyUntilFirstSuccess":1}]},"strange.name":{"a/b":"x"},"__proto__":{"safe":"value"}}');
const original=JSON.stringify(doc),leaves=m.leaves(doc,[['ID'],['Info','Null']]);
assert.equal(leaves.length,7);assert.equal(leaves.find(l=>l.name==='ID').readOnly,true);
assert.equal(m.pathText(['Schedules','Schedule','0','OnlyUntilFirstSuccess']),'Task.Schedules.Schedule[0].OnlyUntilFirstSuccess');
assert.equal(m.pathText(['strange.name','a/b']),'Task["strange.name"]["a/b"]');
assert.throws(()=>m.get(doc,['missing']));assert.throws(()=>m.set(doc,['missing'],1));
const clone=m.clone(doc);m.set(clone,['__proto__','safe'],'updated');assert.equal({}.safe,undefined);assert.equal(doc.__proto__.safe,'value');
assert.equal(JSON.stringify(doc),original);assert.equal(m.parse(' first\n second ','old'),' first\n second ');
for(const [input,current,expected]of [['false',true,false],['true',false,true],['0',1,0],['-10',0,-10],['1.25',1.5,1.25]])assert.equal(m.parse(input,current),expected);
for(const [input,current]of [['yes',true],['1',false],['NaN',1],['0.5',1],['01',1],['9007199254740992',0],['x',null]])assert.throws(()=>m.parse(input,current));
const leaf=leaves.find(l=>l.path.at(-1)==='OnlyUntilFirstSuccess');
assert.equal(m.match(leaf,'onlyuntilfirstsuccess','name','0'),true);
assert.equal(m.match(leaf,'Task.Schedules.Schedule[*].OnlyUntilFirstSuccess','path',''),true);
assert.equal(m.match(leaf,'Task.Schedules.Schedule[1].OnlyUntilFirstSuccess','path',''),false);
assert.equal(m.match(leaf,'OnlyUntilFirstSuccess','name','1'),false);
assert.equal(m.match(leaf,'Task.Schedules.Schedule[0].OnlyUntilFirstSuccess','path','0'),true);
const flag={name:'DoIfFailure',pathText:'Task.NextActions.NextAction[0].DoIfFailure',readOnly:false};
for(const [query,value,expected]of [
 ['DoIfFailure=1',1,true],['doiffailure = 1',0,false],['DoIfFailure!=1',0,true],['DoIfFailure!=1','1',false],
 ['DoIfFailure<2',1,true],['DoIfFailure<=1',1,true],['DoIfFailure>1',1,false],['DoIfFailure>=1','1',true],
 ['DoIfFailure=1',true,true],['DoIfFailure = 0',false,true],['DoIfFailure > 0','',false],['DoIfFailure<2','words',false],
 ['DoIfFailure=1','11',false],['Task.NextActions.NextAction[*].DoIfFailure=1',1,true],['NextActions.NextAction[0].DoIfFailure=1',1,true],
 ['DoIfFailure=1',{not:'a scalar'},false],['NextAction',1,true],['random',1,false]
])assert.equal(m.compileTreeSearch(query)(flag,value),expected,query+' / '+JSON.stringify(value));
const nameLeaf={name:'Name',pathText:'Task.Name',readOnly:false};
for(const [query,value,expected]of [['Name contains invoice','Monthly INVOICE',true],['Name CONTAINS "a=b"','a=b task',true],
 ['Name=""','',true],['Name=""',null,false],['Name=Report','report',true],['Name!=Report','REPORT',false],['Name contains a.*','a.* literal',true],
 ['Name starts with invoice','INVOICE monthly',true],['Name StArTs WiTh invoice','Monthly INVOICE',false],
 ['Name starts   with "a.*"','a.* literal',true],['Name starts with "a.*"','abc literal',false],
 ['Name starts with ""','',true],['Name starts with " quoted"',' quoted text',true],
 ['invoice','INVOICE',true],['Name<z','a',false],['Name>=-2.5','-2',true]])assert.equal(m.compileTreeSearch(query)(nameLeaf,value),expected,query);
assert.equal(m.compileTreeSearch('Secret=null')({name:'Secret',pathText:'Task.Secret',readOnly:true},null),false,'Masked values cannot match comparisons');
assert.equal(m.compileTreeSearch('null')({name:'Secret',pathText:'Task.Secret',readOnly:true},null),false,'Masked placeholders are not searchable values');
assert.equal(m.compileTreeSearch('FTP')({name:'Type',pathText:'Task.steps[0].Source.Type',readOnly:true},'FTP'),true,'Visible read-only values are searchable');
for(const query of ['DoIfFailure=','DoIfFailure <','Name contains ','Name starts with ','Name STARTS   WITH','Name starts with "open','Name="open','=1'])assert.throws(()=>m.compileTreeSearch(query),undefined,query);
const task={original:doc,document:m.clone(doc),leaves};m.set(task.document,['Info','Description'],'new');
assert.equal(m.changes(task).length,1);assert.equal(m.changes(task)[0].before,' A ');
assert.equal(m.changes(task),m.changes(task),'Unchanged documents reuse their diff');m.set(task.document,['Info','Description'],'other');assert.equal(m.changes(task)[0].value,'other');m.set(task.document,['Info','Description'],'new');
const savedBaseline=m.clone(task.document);task.original=savedBaseline;assert.equal(m.changes(task).length,0,'A new baseline invalidates the diff');task.original=doc;assert.equal(m.changes(task).length,1);
const fresh={definition:m.clone(doc),readOnlyPaths:[['ID']]};fresh.definition.Info.Description='Concurrent';
assert.equal(m.rebase(task,fresh).Info.Description,'new');assert.equal(fresh.definition.Info.Description,'Concurrent');
fresh.readOnlyPaths.push(['Info','Description']);assert.throws(()=>m.rebase(task,fresh),/read-only/);
const stepDoc={steps:[{Source:{ID:'11',FileMask:'*.*'}}]},stepTask={original:stepDoc,document:m.clone(stepDoc),leaves:m.leaves(stepDoc)};
m.set(stepTask.document,['steps','0','Source','FileMask'],'*.csv');const different={definition:{steps:[{Source:{ID:'12',FileMask:'*.*'}}]},readOnlyPaths:[]};
assert.throws(()=>m.rebase(stepTask,different),/structure changed/);
const editor=read('wwwroot/js/editors/task-json-editor.js');
assert.ok(!editor.includes('innerHTML'),'Native strings are rendered as text');assert.ok(!/localStorage|sessionStorage/.test(editor));
assert.match(editor,/view === 'review' \? 'Save' : 'Review Changes'/);assert.match(editor,/if\(!await validateAll\(\)\)return/);
const access=read('wwwroot/js/object-access.js');assert.match(access,/value === 'json editor'\) return 'Edit'/);
const settings=read('Views/Configuration/Settings.cshtml');assert.match(settings,/data-setting="taskJsonEditor"/);
const config=read('wwwroot/js/configuration.js');assert.match(config,/taskJsonEditor: checked\('taskJsonEditor'\)/);
const middleware=read('Services/MoveIt/ObjectEditLeaseMiddleware.cs');assert.ok(middleware.includes('or "TaskJsonEditor"'));
for(const file of ['wwwroot/js/editors/task-json-editor.js','wwwroot/js/editors/task-json-model.js','wwwroot/js/editors/object-edit-lease.js'])new vm.Script(read(file));
console.log('PASS Task JSON scalar types, literal paths, prototype-safe edits, protected leaves, replacements, recovery, local-only changes, gate, permissions and shared checkout integration.');

