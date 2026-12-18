"""Windows group integration test, using a private pipe, temporary catalog and mock Stream Deck."""
import asyncio, base64, json, shutil, subprocess, tempfile, uuid
from pathlib import Path
from websockets.asyncio.server import serve

repo=Path(__file__).resolve().parents[1]
plugin=repo/'dev.kerosene.controls.sdPlugin'
action='dev.kerosene.controls.group'
pipe='KeroGroupTest.'+uuid.uuid4().hex

def build(root):
    host=root/'Host'
    shutil.copytree(repo/'Host',host,ignore=shutil.ignore_patterns('bin','obj'))
    file=host/'Trainer.cs'
    s=file.read_text(encoding='utf-8')
    path='Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)'
    assert s.count('Kerosene.StreamDeck.v1')==1 and s.count(path)==1
    file.write_text(s.replace('Kerosene.StreamDeck.v1',pipe).replace(path,'AppContext.BaseDirectory'),encoding='utf-8')
    copy=root/'plugin'
    shutil.copytree(plugin,copy,ignore=shutil.ignore_patterns('bin'))
    subprocess.run(['dotnet','publish',str(host),'-c','Release','-o',str(copy/'bin'),'--nologo'],check=True)
    return copy

class Bridge(asyncio.Protocol):
    states={}
    sent=[]
    reject=''
    delay=0
    sid='abc'
    batched=True
    legacy_read=False
    def connection_made(self,transport):
        self.transport=transport
        self.buf=b''
    def data_received(self,data):
        self.buf+=data
        if b'\n' not in self.buf:return
        op,*fields=self.buf.decode().strip('\n').split('\t')
        result='OK'
        if op=='hello':
            result+='\t'+self.sid+('\tswitches' if self.batched else '')
        elif op=='states':
            Bridge.legacy_read=True
            for key in fields[2:]:
                if key in self.states:result+=f'\n{key}\t{self.states[key]}'
        elif op=='switches':
            result+='\t'+self.sid
            for n,row in enumerate(fields[2::3]):
                if row in self.states: result+=f'\n{n}\t{self.states[row]}'
        elif op=='spec':
            row=fields[2]
            if row in self.states:result+='\ttoggle'
            elif row=='style':result+='\tlist\tCalm (obeys traffic)\tFast (avoids traffic)\tAggressive (rushed)\tOff-Road (shortest way)'
            elif row=='cash':result+='\tlist\t$500\t$1,000'
            elif row=='level':result+='\tint\t0\t6\t1'
            elif row=='ratio':result+='\treal\t0\t1\t0.05'
            elif row=='text':result+='\ttext\t40'
            elif row!='clear':result='ERR\tMissing'
        elif op in ('preset','run'):
            page,title,row,*args=fields
            self.sent.append((row,*args))
            if row==self.reject: result='ERR\tRejected'
            elif row in self.states:
                self.states[row]=args[1] if args else ('off' if self.states[row]=='on' else 'on')
        else:result='ERR\tNo catalog in test'
        def reply():
            if not self.transport.is_closing(): self.transport.write((result+'\n.\n').encode())
        asyncio.get_running_loop().call_later(self.delay,reply)

def row(k,kind='toggle',v='on'):
    return dict(pageKey='p'+k,pageTitle='title',rowKey=k,rowType=kind,presetKind=kind,presetValue=v)

async def test(copy):
    names=['God Mode','Police Ignore You','Never Wanted','No Reload','Infinite Ammo']
    states=Bridge.states
    states.update(dict.fromkeys(names,'off'))
    groups=[row(k) for k in names]
    sent=Bridge.sent
    loop=asyncio.get_running_loop()
    listeners=await loop.start_serving_pipe(Bridge,r'\\.\pipe'+'\\'+pipe)
    done=loop.create_future()
    async def session(ws):
        try:
            def check(cond,why):
                if not cond: raise AssertionError((why,sent[-17:],events[-6:]))
            assert json.loads(await ws.recv())['event']=='registerPlugin'
            events=[]
            async def capture():
                async for msg in ws:
                    m=json.loads(msg)
                    if m['event']=='setImage':
                        art=base64.b64decode(m['payload']['image'].split(',')[1])
                        events.append(next(p.name for p in (copy/'images').glob('*.png') if p.read_bytes()==art))
                    elif m['event'] in ['showOk','showAlert']:events.append(m['event'])
                    elif m['event']=='setTitle':events.append(m['payload']['title'])
            reader=asyncio.create_task(capture())
            async def emit(steps,mode='apply',event='keyDown',icon='group',single=False):
                cfg=dict(caption='Heist',icon=icon,steps=steps,mode=mode)
                await ws.send(json.dumps(dict(context='key',action=action if not single else 'dev.kerosene.controls.trainer',
                    event=event,payload=dict(settings=cfg if not single else steps[0]))))
            async def wait(predicate,reason):
                end=loop.time()+5
                while loop.time()<end:
                    if predicate():return
                    await asyncio.sleep(.01)
                check(False,reason)
            async def good(items,mode='apply',single=False):
                sent.clear()
                n=events.count('showAlert')
                await emit(items,mode,single=single)
                await wait(lambda:len(sent)>=len(items),'writes')
                await asyncio.sleep(.02)
                check(n==events.count('showAlert') and len(sent)==len(items),'exactly once')
            async def bad(items,expected=0,mode='apply'):
                sent.clear()
                n=events.count('showAlert')
                await emit(items,mode)
                await wait(lambda:events.count('showAlert')>n,'alert')
                check(len(sent)==expected,'fail closed')
            await emit(groups,event='willAppear')
            await wait(lambda:'group-off@2x.png' in events and 'Heist' in events,'title / off')
            states[names[0]]='on'
            await wait(lambda:'group-mixed@2x.png' in events,'partial')
            await good(groups)
            await wait(lambda:'group-on@2x.png' in events,'active')
            for mask in range(32):
                for i,k in enumerate(names):states[k]='on' if mask & 1<<i else 'off'
                await good(groups,'switch')
                target='off' if mask==31 else 'on'
                check(sent==[(k,'toggle',target) for k in names],'smart switch')
            await good(groups);await good(groups)
            check(all(states[k]=='on' for k in names),'idempotence')
            await good([row(names[0],'toggle','off'),row(names[1])])
            check(states[names[0]]=='off' and states[names[1]]=='on','per step off')
            other=[row('clear','',''),row('cash','list','$1,000'),row('level','int','3'),row('ratio','real','0.35'),row('text','text','car')]
            await good(groups+other,'switch')
            check(sent[-5:]==[('clear',),('cash','list','$1,000'),('level','int','3'),('ratio','real','0.35'),('text','text','car')],'order and values')
            sent.clear()
            await emit(groups+other,'switch')
            await wait(lambda:len(sent)>=5,'reverse')
            await asyncio.sleep(.08)
            check(sent==[(k,'toggle','off') for k in names],'skip one-shots')
            await bad([]);await bad(groups+groups)
            await bad(groups+[row('gone')]);await bad(groups+[row('cash','list','$999')])
            await bad(groups+[row('level','int','9')]);await bad(groups+[row('text','text','a\tb')])
            await bad(other,mode='switch')
            Bridge.reject=names[1]
            await bad(groups,expected=2)
            Bridge.reject=''
            states.update({'extra'+str(i):'off' for i in range(12)})
            full=groups+[row('extra'+str(i)) for i in range(11)]
            await good(full);await bad(full+[row('extra11')])
            await good([row(names[0],'','')],single=True)
            check(sent==[(names[0],)],'single keys unchanged')
            choices=['Calm (obeys traffic)','Fast (avoids traffic)','Aggressive (rushed)']
            cycle=dict(row('style','list',''),label='Driving Style',presetKind='cycle',cycleValues=choices[:2])
            await emit([cycle],event='willAppear',single=True)
            await wait(lambda:'Driving\nStyle' in events or 'Driving Style' in events,'cycle key ready')
            for index in (0,1,0):
                await good([cycle],single=True)
                check(sent==[('style','list',choices[index])],'two choices')
                check(events[-1]==['Calm','Fast'][index],'short label')
            for invalid in [[],choices[:1],choices[:1]*2,choices+['removed']]:
                sent.clear();n=events.count('showAlert')
                await emit([dict(cycle,cycleValues=invalid)],single=True)
                await wait(lambda:events.count('showAlert')>n,'invalid subset')
                check(not sent,'no fallback to default')
            cycle.update(cycleValues=choices)
            sent.clear();n=events.count('showAlert')
            Bridge.reject='style'
            await emit([cycle],single=True)
            await wait(lambda:events.count('showAlert')>n,'failed preset')
            Bridge.reject=''
            sent.clear()
            for i in range(4):await emit([cycle],single=True)
            await wait(lambda:len(sent)==4,'quick cycle')
            check(sent==[('style','list',k) for k in choices+choices[:1]],'failed press skipped a value or sequence wrong')
            await asyncio.sleep(.075)
            await good([row('style','list',choices[2])],single=True)
            check(sent==[('style','list',choices[2])],'fixed style')
            print('Passed: list cycles, key title, 2/3 values, fast presses, stale choices, failure and retry.')
            Bridge.delay=.035
            sent.clear();n=events.count('showAlert')
            await emit(groups);await emit(groups)
            await wait(lambda:len(sent)==5 and events.count('showAlert')>n,'suppress double press')
            await asyncio.sleep(.23)
            check(len(sent)==5 and 'showOk' not in events,'no repeat or success overlay')
            Bridge.delay=0
            await emit(groups,event='willDisappear')
            Bridge.batched=False
            Bridge.sid='legacy'
            await emit(groups,event='willAppear')
            # Wait for the ordinary watcher to learn the older bridge session.
            await wait(lambda:Bridge.legacy_read,'watcher reconnected to older trainer')
            await good(groups)
            check(sent==[(k,'toggle','on') for k in names],'old per-page protocol')
            await emit(groups,event='willDisappear')
            print('Passed: fallback after reload to the older per-page switch protocol.')
            await ws.close()
            await reader
            done.set_result(True)
        except Exception as e:
            if not done.done():done.set_exception(e)
    async with serve(session,'127.0.0.1',0) as server:
        args=[str(copy/'bin/KeroseneDeck.exe'),'-port',str(server.sockets[0].getsockname()[1]),
            '-pluginUUID','dev.kerosene.controls','-registerEvent','registerPlugin','-info','{}']
        proc=await asyncio.create_subprocess_exec(*args,cwd=copy)
        try:await asyncio.wait_for(done,30)
        finally:
            for listener in listeners:listener.close()
            try:await asyncio.wait_for(proc.wait(),3)
            except asyncio.TimeoutError:
                proc.terminate();await proc.wait()
    print('Passed: 32 switch combinations, group states, values, activation only, 16 steps, invalid bindings, partial failure, single keys and overlap.')

if __name__=='__main__':
    with tempfile.TemporaryDirectory() as tmp:asyncio.run(test(build(Path(tmp))))
