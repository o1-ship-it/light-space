'use strict';
// Loaded in the disposable independent VS Code profile only. The agent
// selects one of two fixed modes in the first authenticated exchange.
const vscode = require('vscode');
const fs = require('node:fs');
const path = require('node:path');
const net = require('node:net');

function keys(request, names) {
    if (!request || typeof request !== 'object' || Array.isArray(request) ||
        Object.keys(request).length !== names.length ||
        names.some(k=>!Object.prototype.hasOwnProperty.call(request,k))) throw Error('op');
}

function delay() { return new Promise(resolve=>setTimeout(resolve,30)); }

function stamp(stat) {
    if (!stat.isFile() || stat.isSymbolicLink() || stat.nlink!==1n || stat.size>8192n) throw Error('file');
    return [stat.dev,stat.ino,stat.birthtimeNs].join('/');
}

// Checked byte-for-byte. A save may legitimately replace the file. The
// project worker also pins both NTFS handles during snapshot transfer.
function disk(item, expected, saving=false) {
    const file=item.file;
    const identity=stamp(fs.lstatSync(file,{bigint:true}));
    if (fs.realpathSync(file).toLowerCase()!==file.toLowerCase() ||
        !saving && item.identity && item.identity!==identity) throw Error('file');
    const fd=fs.openSync(file,'r');
    try {
        const stat=fs.fstatSync(fd,{bigint:true});
        const bytes=Buffer.from(expected,'utf8');
        if (stamp(stat)!==identity || Number(stat.size)!==bytes.length ||
            bytes.toString('utf8')!==expected) throw Error('verify');
        const value=Buffer.alloc(bytes.length+1);
        const length=fs.readSync(fd,value,0,value.length,0);
        if (length!==bytes.length || !value.subarray(0,length).equals(bytes) ||
            stamp(fs.lstatSync(file,{bigint:true}))!==identity) throw Error('verify');
    } finally { fs.closeSync(fd); }
    return identity;
}

async function project(root) {
    // Each model has a separate identity and version. A tab can disappear
    // while its clean TextDocument remains cached by VS Code.
    function entry(name, language) {
        const file=path.join(root,'work',name);
        return {name,language,file,uri:vscode.Uri.file(file),saved:'',text:'',dirty:false};
    }
    const main=entry('main.py','python'), input=entry('input.txt','plaintext');
    const pair=[main,input], groups=vscode.window.tabGroups;
    let active=main, generation=1, closed=false;
    function other() { return active===main ? input : main; }

    function matches(item,uri) { return uri?.toString()===item.uri.toString(); }
    function model(item,doc) {
        if (!doc || doc.isClosed || !matches(item,doc.uri) || doc.languageId!==item.language) return false;
        const docs=vscode.workspace.textDocuments.filter(x=>matches(item,x.uri));
        return docs.length===1 && docs[0]===doc;
    }
    function tabFor(item) {
        const tabs=groups.activeTabGroup.tabs.filter(t=>t.input instanceof vscode.TabInputText &&
            matches(item,t.input.uri));
        return tabs.length===1 ? tabs[0] : null;
    }
    function selected(target,missing) {
        if (groups.all.length!==1 || groups.activeTabGroup.tabs.length!==(missing ? 1 : 2) ||
            vscode.window.activeTextEditor?.document!==target.doc) return false;
        for (const item of pair) {
            const tab=tabFor(item);
            if (missing===item) {
                if (tab || groups.all.some(g=>g.tabs.some(t=>matches(item,t.input?.uri)))) return false;
            } else if (!tab || item.tab && tab!==item.tab || !model(item,item.doc) ||
                tab.isDirty!==item.doc.isDirty || (item===target)!==(tab===groups.activeTabGroup.activeTab))
                return false;
        }
        return true;
    }
    async function waitFor(target,missing) {
        for (let i=0;i<80;i++) {
            if (selected(target,missing)) return;
            await delay();
        }
        throw Error(missing?'close':'inactive');
    }
    function unchanged(item) {
        if (!model(item,item.doc)) throw Error('inactive');
        if (item.doc.version!==item.version || item.doc.isDirty!==item.dirty ||
            item.doc.getText()!==item.text) throw Error('stale');
        if (item!==active && item.dirty) throw Error('dirty');
        disk(item,item.saved);
    }
    function verify() {
        if (closed || !selected(active)) throw Error('inactive');
        for (const item of pair) unchanged(item);
    }
    function verifyClosed() {
        if (!closed || !selected(other(),active)) throw Error('close');
        unchanged(other());
        if (active.doc.isClosed) {
            if (vscode.workspace.textDocuments.some(d=>matches(active,d.uri))) throw Error('stale');
            disk(active,active.saved);
        } else unchanged(active);
    }

    async function open(item) {
        disk(item,item.saved);
        const doc=await vscode.workspace.openTextDocument(item.uri);
        if (!model(item,doc) || doc.isDirty || doc.getText()!==item.saved ||
            item.doc && !item.doc.isClosed && (doc!==item.doc || doc.version!==item.version)) throw Error('verify');
        item.doc=doc;
        item.version=doc.version;
        item.tab=null;
        await vscode.window.showTextDocument(doc,{preview:false});
    }
    for (const item of pair) item.identity=disk(item,'');
    await open(input);
    await open(main);
    await waitFor(main);
    for (const item of pair) item.tab=tabFor(item);
    verify();

    function result(op) {
        const reply={ok:true,active:active.name,version:active.version,generation,dirty:active.dirty};
        if (op==='snapshot') reply.project={code:main.text,stdin:input.text};
        else if (op!=='close' && op!=='probe') reply.text=active.text;
        return reply;
    }

    async function perform(request) {
        keys(request,['op','active','version','generation','value']);
        const {op,value}=request;
        if (request.active!==active.name || request.version!==active.version ||
            request.generation!==generation) throw Error('stale');
        if (typeof value!=='string' || value.length>2000 || op!=='replace' && value!=='') throw Error('size');
        // A grant may have ended between the clean close and reopen.
        // A probe verifies both saved files and the surviving tab without
        // opening anything or changing editor selection.
        if (closed && op==='probe') {
            verifyClosed();
            return result(op);
        }
        if (op==='reopen') {
            verifyClosed();
            const oldTab=active.tab;
            await open(active);
            await waitFor(active);
            active.tab=tabFor(active);
            if (active.tab===oldTab) throw Error('close');
            closed=false;
            generation++;
            verify();
            return result(op);
        }

        verify();
        const doc=active.doc;
        if (op==='replace') {
            const editor=vscode.window.activeTextEditor;
            const range=new vscode.Range(doc.positionAt(0),doc.positionAt(active.text.length));
            if (editor?.document!==doc || !await editor.edit(edit=>edit.replace(range,value))) throw Error('edit');
            await waitFor(active);
            const text=doc.getText();
            if (text.length>2000 || text.replace(/\r\n/g,'\n')!==value.replace(/\r\n/g,'\n') ||
                !doc.isDirty && text!==active.saved || doc.version<active.version ||
                doc.version===active.version && text!==active.text) throw Error('verify');
            active.text=text;
            active.version=doc.version;
            active.dirty=doc.isDirty;
        } else if (op==='save') {
            if (!active.dirty || !await doc.save()) throw Error('save');
            await waitFor(active);
            if (doc.isDirty || doc.version!==active.version || doc.getText()!==active.text) throw Error('verify');
            active.identity=disk(active,active.text,true);
            active.saved=active.text;
            active.dirty=false;
        } else if (op==='close') {
            if (active.dirty) throw Error('dirty');
            if (!await groups.close(active.tab)) throw Error('close');
            closed=true;
            await waitFor(other(),active);
            verifyClosed();
            return result(op);
        } else if (op==='switch') {
            if (active.dirty) throw Error('dirty');
            const target=other();
            await vscode.window.showTextDocument(target.doc,{preview:false});
            await waitFor(target);
            active=target;
            generation++;
        } else if (op==='snapshot') {
            if (pair.some(item=>item.doc.isDirty)) throw Error('dirty');
        } else if (op!=='read' && op!=='probe') throw Error('op');
        verify();
        return result(op);
    }
    return {perform,initial:result('project')};
}

async function single(root) {
    const file = path.join(root, 'work', 'LightSpace.txt');
    const uri = vscode.Uri.file(file);
    const item={file,saved:''};
    item.identity=disk(item,'');
    const groups=vscode.window.tabGroups;
    function verify() { disk(item,item.saved); }
    let doc, closedVersion, reopening=false;
    function empty() {
        return groups.all.length===1 && groups.activeTabGroup.tabs.length===0 &&
            !vscode.window.activeTextEditor && vscode.window.visibleTextEditors.length===0;
    }
    function vacant(version) {
        if (!closedVersion || closedVersion!==version) throw Error('stale');
        if (!empty()) throw Error('inactive');
        verify();
        if (vscode.workspace.textDocuments.some(d=>d.uri.toString()===uri.toString() &&
            (d.isDirty || d.getText()!==item.saved))) throw Error('verify');
    }
    async function open() {
        doc = await vscode.workspace.openTextDocument(uri);
        await vscode.window.showTextDocument(doc, { preview:false });
        // The editor model, active tab and extension-host selection can arrive
        // in different updates. Observe the exact target without reopening it.
        for (let i=0; i<80; i++) {
            if (!doc.isClosed && vscode.window.activeTextEditor?.document===doc &&
                vscode.window.tabGroups.activeTabGroup.activeTab?.input?.uri?.toString()===uri.toString())
                return;
            await new Promise(r=>setTimeout(r,30));
        }
        throw Error('inactive');
    }
    await open();
    function selected() {
        verify();
        if (doc.isClosed || doc.uri.toString() !== uri.toString() ||
            vscode.window.activeTextEditor?.document !== doc || doc.languageId !== 'plaintext' ||
            groups.all.length!==1 || groups.activeTabGroup.tabs.length!==1 ||
            !(groups.activeTabGroup.activeTab?.input instanceof vscode.TabInputText) ||
            groups.activeTabGroup.activeTab.input.uri.toString()!==uri.toString())
            throw Error('inactive');
    }
    async function perform({op, version, value}) {
        if (op==='vacant' || op==='reopen') {
            if (op==='vacant' && reopening && !empty()) {
                // showTextDocument may have taken effect before failing. Inspect only.
                if (!closedVersion || closedVersion!==version) throw Error('stale');
                selected();
                if (doc.isDirty || doc.getText()!==item.saved) throw Error('verify');
                closedVersion=undefined;
                reopening=false;
                return {ok:true, text:item.saved, version:doc.version, dirty:false, closed:false};
            }
            vacant(version);
            if (op==='vacant') return {ok:true, text:item.saved, version, dirty:false, closed:true};
            // The host already consumed the action ID. Keep the saved binding until
            // the tab, model and disk have all been checked, even on a rejected promise.
            reopening=true;
            try {
                await open();
                selected();
                if (doc.isDirty || doc.getText()!==item.saved) throw Error('verify');
            } catch { throw Error('partial'); }
            closedVersion=undefined;
            reopening=false;
            return {ok:true, text:item.saved, version:doc.version, dirty:false};
        }
        if (closedVersion) throw Error('inactive');
        selected();
        if (op !== 'read' && doc.version !== version) throw Error('stale');
        if (op === 'replace') {
            if (typeof value !== 'string' || value.length > 2000) throw Error('size');
            const change = new vscode.WorkspaceEdit();
            change.replace(uri, new vscode.Range(doc.positionAt(0),doc.positionAt(doc.getText().length)), value);
            if (!await vscode.workspace.applyEdit(change)) throw Error('edit');
            selected();
            if (doc.getText().replace(/\r\n/g,'\n') !== value.replace(/\r\n/g,'\n')) throw Error('verify');
        } else if (op === 'save') {
            const expected=doc.getText();
            if (!await doc.save()) throw Error('save');
            if (doc.isDirty || doc.getText()!==expected) throw Error('verify');
            item.identity=disk(item,expected,true);
            item.saved=expected;
            selected();
        } else if (op === 'close') {
            if (doc.isDirty || doc.getText()!==item.saved) throw Error('dirty');
            // VS Code may keep a closed tab’s text model cached. Verify the tab and the physical file separately.
            const tabs=vscode.window.tabGroups;
            const tab=tabs.activeTabGroup.activeTab;
            if (tab?.input?.uri?.toString()!==uri.toString() || !await tabs.close(tab))
                throw Error('close');
            for (let i=0; i<80 && !empty(); i++) await delay();
            if (!empty()) throw Error('close');
            closedVersion=version;
            vacant(version);
            return {ok:true, text:item.saved, version, dirty:false};
        } else if (op !== 'read') throw Error('op');
        return {ok:true, text:doc.getText(), version:doc.version, dirty:doc.isDirty};
    }
    return perform;
}

exports.activate = async context => {
    const root = path.dirname(__dirname);
    const id = /^LightSpace-Task-([a-f0-9]{32})$/i.exec(path.basename(root));
    if (!id || process.env.USERNAME !== 'LightSpaceAgent') return;
    const socket = net.connect('\\\\.\\pipe\\LightSpace.Code.' + id[1]);
    context.subscriptions.push({dispose: () => socket.destroy()});
    let buffer = Buffer.alloc(0), busy = false;
    let perform, started=false;
    async function dispatch(request) {
        if (!started) {
            started=true;
            if (request?.op==='project') {
                keys(request,['op']);
                const bound=await project(root);
                perform=bound.perform;
                return bound.initial;
            }
            keys(request,['op','value','version']);
            if (request.op!=='read' || request.value!=='' || request.version!==0) throw Error('op');
            const legacy=await single(root);
            perform=message=>{
                keys(message,['op','value','version']);
                return legacy(message);
            };
        }
        if (!perform) throw Error('inactive');
        return perform(request);
    }
    socket.on('error',()=>socket.destroy());
    socket.on('data', async data => {
        if (busy || buffer.length + data.length > 32772) return socket.destroy();
        buffer = Buffer.concat([buffer,data]);
        if (buffer.length < 4) return;
        const length = buffer.readUInt32LE(0);
        if (!length || length > 32768 || buffer.length > length+4) return socket.destroy();
        if (buffer.length !== length+4) return;
        busy = true;
        let result;
        try {
            const bytes=buffer.subarray(4);
            const data=bytes.toString('utf8');
            if (!Buffer.from(data,'utf8').equals(bytes)) throw Error('op');
            result=await dispatch(JSON.parse(data));
        }
        catch (err) {
            const known=['file','inactive','stale','size','edit','verify','save','dirty','close','partial','op'];
            result = {ok:false,reason:known.includes(err?.message)?err.message:'other'};
        }
        buffer = Buffer.alloc(0);
        const body = Buffer.from(JSON.stringify(result));
        const header = Buffer.alloc(4);
        header.writeUInt32LE(body.length);
        busy = false;
        socket.write(Buffer.concat([header,body]));
    });
};
