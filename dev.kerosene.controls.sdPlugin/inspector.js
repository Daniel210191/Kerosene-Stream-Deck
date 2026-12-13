"use strict";
const $=id=>document.getElementById(id);
let ws,context,action,settings={},stack=[""],offset=0,token=0,timer=0;
function send(event,payload){if(ws?.readyState===WebSocket.OPEN)ws.send(JSON.stringify({event,action,context,payload}));}
let strings;
function selected(){ if(!strings)return; $("captionlabel").hidden=!settings.label; if(document.activeElement!==$("caption"))$("caption").value=settings.caption||""; $("chosen").textContent=settings.label ? strings.chosen.replace("{name}",()=>settings.label) : strings.unassigned; }
let specToken=0,spec=null,binding="";
function readSpec(force=false){
  const id=JSON.stringify([settings.pageKey,settings.pageTitle,settings.rowKey]);
  if(!force && binding===id)return;
  if(binding!==id){spec=null;binding=id;}
  ++specToken;
  drawPreset();
  if(settings.rowKey)send("sendToPlugin",{request:"spec",token:String(specToken),pageKey:settings.pageKey,pageTitle:settings.pageTitle,rowKey:settings.rowKey});
}
function drawPreset(){
  if(!strings)return;
  const kind=spec?.[0], active=settings.presetKind, value=settings.presetValue||"", mode=$("presetMode"),num=$("presetNumber");
  $("preset").hidden=!kind && !active;
  $("presetLabel").textContent=strings.buttonValue;
  mode.replaceChildren(new Option(strings.trainerDefault,""));
  const numeric=kind==="int" || kind==="real";
  const text=kind==="text", input=$("presetText");
  if(numeric||text)mode.add(new Option(strings.fixed,"fixed"));
  if(kind==="toggle"){mode.add(new Option(strings.on,"on"));mode.add(new Option(strings.off,"off"));}
  if(kind==="list")for(const choice of spec.slice(1))mode.add(new Option(choice,choice));
  let chosen=active ? ((numeric||text) && active===kind ? "fixed" : value) : "";
  if(active && (!kind || active!==kind || ![...mode.options].some(o=>o.value===chosen))){
    const old=new Option(strings.unavailable+" ("+value+")","@unavailable");old.disabled=true;mode.add(old);chosen=old.value;
  }
  mode.value=chosen;num.hidden=!numeric || chosen!=="fixed";
  input.hidden=!text || chosen!=="fixed";
  if(text){
    input.maxLength=Number(spec[1]);input.setAttribute("aria-label",strings.fixed);
    if(document.activeElement!==input)input.value=value;
    input.setAttribute("aria-invalid",String(!value.trim() || new TextEncoder().encode(value).length>input.maxLength));
  }
  $("bounds").textContent=numeric && !num.hidden ? spec[1]+" – "+spec[2]+" · "+spec[3] : "";
  if(numeric){[num.min,num.max,num.step]=spec.slice(1);num.setAttribute("aria-label",strings.fixed);if(document.activeElement!==num)num.value=value;num.setAttribute("aria-invalid",String(!num.validity.valid));}
}
function savePreset(kind,value){settings.presetKind=kind;settings.presetValue=value;send("setSettings",settings);drawPreset();}
$("presetMode").onchange=()=>{
  const v=$("presetMode").value;
  if(!v)return savePreset("","");
  const kind=spec[0];savePreset(kind,(kind==="int"||kind==="real")?spec[1]:kind==="text"?"":v);
};
$("presetNumber").oninput=()=>{const n=$("presetNumber");savePreset(spec[0],n.value);};
$("presetText").oninput=()=>savePreset("text",$("presetText").value);
function assign(s){settings=s;send("setSettings",settings);selected();readSpec(true);}
function request(live=true){send("sendToPlugin",{id:stack.at(-1),query:$("query").value.trim(),offset:String(offset),token:String(++token),live:live?"yes":"no",localize:strings?"no":"yes"});}
function go(id){stack.push(id);offset=0;$("query").value="";request();}
function bind(r){assign({pageKey:r.pageKey,pageTitle:r.pageTitle,rowKey:r.rowKey,label:r.label,iconPath:r.path});}
function button(label,fn,cls){const b=document.createElement("button");b.type="button";b.textContent=label;b.className=cls;b.onclick=fn;return b;}
let lastView="",wasOnline=false;
function render(v){
  if(v.online && !wasOnline)readSpec(true);
  wasOnline=v.online;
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
  ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.event==="sendToPropertyInspector" && m.payload.request==="spec"){
      if(m.payload.token===String(specToken)){
        spec=m.payload.spec;
        if(Array.isArray(spec) && (settings.rowType||"")!==(spec[0]||"")){settings.rowType=spec[0]||"";send("setSettings",settings);}
        drawPreset();
      }
      return;
    }
    if(m.event==="sendToPropertyInspector" && m.payload.token===String(token)){
      if(m.payload.strings){
        strings=m.payload.strings;
        document.documentElement.lang=m.payload.lang.replace("_","-");
        $("captiontext").textContent=strings.caption;$("caption").placeholder=strings.automatic;
        $("query").placeholder=strings.search+" …";$("query").setAttribute("aria-label",strings.search);
        $("back").title=strings.back;$("prev").setAttribute("aria-label",strings.prev);$("next").setAttribute("aria-label",strings.next);
        selected();readSpec();
      }
      if(strings)render(m.payload.view);
    }
    if(m.event==="didReceiveSettings"){settings=m.payload.settings||{};selected();readSpec();drawPreset();}};
  ws.onclose=()=>clearInterval(timer);
};
$("caption").oninput=()=>{settings.caption=$("caption").value;send("setSettings",settings);};
let debounce;
$("query").oninput=()=>{clearTimeout(debounce);++token;offset=0;debounce=setTimeout(()=>request(false),120);};
$("back").onclick=()=>{if($("query").value)$("query").value="";else if(stack.length>1)stack.pop();offset=0;request();};
