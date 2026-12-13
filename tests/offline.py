"""Exercise the published plugin over the Stream Deck event protocol. Requires websockets."""
import asyncio, json, sys
from pathlib import Path
from websockets.asyncio.server import serve

async def main():
    plugin = Path(sys.argv[1]).resolve()
    complete = asyncio.get_running_loop().create_future()
    async def session(ws):
        try:
            async def recv(): return json.loads(await asyncio.wait_for(ws.recv(), 6))
            async def send(ev,payload,action="trainer"):
                await ws.send(json.dumps(dict(event=ev,context="key-fixture",action="dev.kerosene.controls."+action,payload=payload)))
            async def view(id="",query="",offset=0):
                await send("sendToPlugin",dict(id=id,query=query,offset=str(offset),token="test",live="no"))
                m=await recv()
                assert m["event"]=="sendToPropertyInspector" and m["context"]=="key-fixture"
                return m["payload"]["view"]
            assert (await recv())["event"]=="registerPlugin"
            root=await view()
            assert 5<=len(root["entries"])<=32
            player=next(r for r in root["entries"] if r["rowKey"]=="Player")
            rows=await view(player["target"])
            assert any(r["rowKey"]=="Wanted Level" for r in rows["entries"])
            found=await view(query="clear wanted")
            r=next(r for r in found["entries"] if r["rowKey"]=="Clear Wanted Level")
            assert r["icon"]=="wanted"
            settings=dict(pageKey=r["pageKey"],pageTitle=r["pageTitle"],rowKey=r["rowKey"],label=r["label"],caption="Fahndung")
            await send("willAppear",dict(settings=settings))
            icon,title=await recv(),await recv()
            assert icon["payload"]["image"].startswith("data:image/png;base64,")
            assert title["payload"]["title"]=="Fahndung"
            async def spec(page,title,row):
                await send("sendToPlugin",dict(request="spec",token="row",pageKey=page,pageTitle=title,rowKey=row))
                reply=(await recv())["payload"]
                assert reply["token"]=="row" and reply["request"]=="spec"
                return reply["spec"]
            cash=await spec("Cash & Bank","Cash & Bank","Add Cash")
            assert cash[0]=="list" and "$1,000" in cash and "$5,000" in cash
            assert await spec("ammo","Ammo","Infinite Ammo")==["toggle"]
            assert await spec("wanted","Wanted Level","Set Wanted Level")==["int","0","6","1"]
            await send("willAppear",dict(settings=dict(pageKey="ammo",pageTitle="Ammo",rowKey="Infinite Ammo")))
            import base64
            icon_data=base64.b64decode((await recv())["payload"]["image"].split(",",1)[1])
            assert icon_data==(plugin/"images"/"focus-unknown@2x.png").read_bytes()
            assert (await recv())["event"]=="setTitle"
            await send("willDisappear",{})
            # No real actions or keyboard input. An empty binding must be rejected before connecting to the trainer.
            await send("keyDown",dict(settings={}))
            assert (await recv())["event"]=="showAlert"
            assert (await recv())["event"]=="logMessage"
            complete.set_result(True)
        except Exception as e:
            complete.set_exception(e)
    async with serve(session,"127.0.0.1",0) as server:
        port=server.sockets[0].getsockname()[1]
        proc=await asyncio.create_subprocess_exec(str(plugin/"bin/KeroseneDeck.exe"),"-port",str(port),
            "-pluginUUID","dev.kerosene.controls","-registerEvent","registerPlugin","-info","{}")
        try:
            await asyncio.wait_for(complete,20)
        finally:
            if proc.returncode is None: proc.terminate()
            await proc.wait()
    print("Passed: registration, offline hierarchy, search, settings, presets, switch art and missing binding")
asyncio.run(main())
