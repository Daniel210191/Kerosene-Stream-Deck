"use strict";
const $=id=>document.getElementById(id);
let ws,context,action,settings={},stack=[""],offset=0,token=0,timer=0;
function send(event,payload){if(ws?.readyState===WebSocket.OPEN)ws.send(JSON.stringify({event,action,context,payload}));}
let strings;
function selected(){ if(!strings)return; $("captionlabel").hidden=!settings.label; if(document.activeElement!==$("caption"))$("caption").value=settings.caption||""; $("chosen").textContent=settings.label ? strings.chosen.replace("{name}",()=>settings.label) : strings.unassigned; }
function assign(s){settings=s;send("setSettings",settings);selected();}
function request(live=true){send("sendToPlugin",{id:stack.at(-1),query:$("query").value.trim(),offset:String(offset),token:String(++token),live:live?"yes":"no",localize:strings?"no":"yes"});}
function go(id){stack.push(id);offset=0;$("query").value="";request();}
function bind(r){assign({pageKey:r.pageKey,pageTitle:r.pageTitle,rowKey:r.rowKey,label:r.label,iconPath:r.path});}
function button(label,fn,cls){const b=document.createElement("button");b.type="button";b.textContent=label;b.className=cls;b.onclick=fn;return b;}
let lastView="";
function render(v){
  const signature=JSON.stringify(v);if(signature===lastView)return;lastView=signature;
  $("status").textContent=v.online?strings.online:strings.offline;
  $("path").textContent=v.title||strings.home;$("back").disabled=stack.length===1 && !$("query").value;
  $("items").replaceChildren();offset=v.offset;
  for(const r of v.entries){
    const row=document.createElement("div");row.className="row";
    const b=button(r.label+(r.target?"  ›":""),()=>r.target?go(r.target):bind(r),"entry");
    if(!r.target && r.ambiguous){b.disabled=true;b.title=strings.ambiguous;}
    if($("query").value && r.path){const hint=document.createElement("span");hint.className="sub";hint.textContent=r.path;b.append(hint);}
    row.append(b);
    if(r.target && r.rowKey && !r.ambiguous){const pick=button("↗",()=>bind(r),"assign");pick.title=strings.openMenu;pick.setAttribute("aria-label",pick.title);row.append(pick);}
    $("items").append(row);
  }
  $("items").scrollTop=0;
  $("range").textContent=v.count?(v.offset+1)+"–"+Math.min(v.offset+v.limit,v.count)+" / "+v.count:strings.noItems;
  $("prev").disabled=!v.offset;$("next").disabled=v.offset+v.limit>=v.count;
  $("prev").onclick=()=>{offset-=v.limit;request(false);};$("next").onclick=()=>{offset+=v.limit;request(false);};
}
window.connectElgatoStreamDeckSocket=(port,uuid,register,info,actionInfo)=>{
  const ai=JSON.parse(actionInfo);action=ai.action;context=uuid;settings=ai.payload.settings||{};selected();
  ws=new WebSocket("ws://127.0.0.1:"+port);
  ws.onopen=()=>{ws.send(JSON.stringify({event:register,uuid}));request();timer=setInterval(()=>{if(!document.hidden && document.activeElement!==$("query") && !$("items").matches(":hover"))request(false);},15000);};
  ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.event==="sendToPropertyInspector" && m.payload.token===String(token)){
      if(m.payload.strings){
        strings=m.payload.strings;
        document.documentElement.lang=m.payload.lang.replace("_","-");
        $("captiontext").textContent=strings.caption;$("caption").placeholder=strings.automatic;
        $("query").placeholder=strings.search+" …";$("query").setAttribute("aria-label",strings.search);
        $("back").title=strings.back;$("prev").setAttribute("aria-label",strings.prev);$("next").setAttribute("aria-label",strings.next);
        selected();
      }
      if(strings)render(m.payload.view);
    }
    if(m.event==="didReceiveSettings"){settings=m.payload.settings||{};selected();}};
  ws.onclose=()=>clearInterval(timer);
};
$("caption").oninput=()=>{settings.caption=$("caption").value;send("setSettings",settings);};
let debounce;
$("query").oninput=()=>{clearTimeout(debounce);++token;offset=0;debounce=setTimeout(()=>request(false),120);};
$("back").onclick=()=>{if($("query").value)$("query").value="";else if(stack.length>1)stack.pop();offset=0;request();};
