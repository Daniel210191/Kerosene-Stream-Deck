"use strict";
const $=id=>document.getElementById(id);
let ws,context,action,settings={},stack=[""],offset=0,token=0,timer=0;
function send(event,payload){if(ws?.readyState===WebSocket.OPEN)ws.send(JSON.stringify({event,action,context,payload}));}
let strings,group=false;
function selected(){ if(!strings||group)return; $("captionlabel").hidden=!settings.label; if(document.activeElement!==$("caption"))$("caption").value=settings.caption||""; $("chosen").textContent=settings.label ? strings.chosen.replace("{name}",()=>settings.label) : strings.unassigned; }
let specToken=0,spec=null,binding="";
function readSpec(force=false){
  if(group)return;
  const id=JSON.stringify([settings.pageKey,settings.pageTitle,settings.rowKey]);
  if(!force && binding===id)return;
  if(binding!==id){spec=null;binding=id;}
  ++specToken;
  drawPreset();
  if(settings.rowKey)send("sendToPlugin",{request:"spec",token:String(specToken),pageKey:settings.pageKey,pageTitle:settings.pageTitle,rowKey:settings.rowKey});
}
function drawCycle(active){
  const area=$("cycle"), list=$("cycleChoices"), note=$("cycleNote");
  area.hidden=!active;
  if(!active)return;
  const options=[...new Set(spec.slice(1))];
  const saved=new Set(Array.isArray(settings.cycleValues)?settings.cycleValues:[]);
  const rows=[...new Set([...options,...saved])];
  const scroll=list.scrollTop;
  function refresh(){
    const stale=[...saved].some(v=>!options.includes(v));
    note.textContent=stale?strings.unavailable:saved.size<2?strings.cycleMin:strings.cycleHelp;
    note.classList.toggle("warning",stale||saved.size<2);
    $("cycleCount").textContent=saved.size+" / "+options.length;
  }
  list.replaceChildren();
  for(const item of rows){
    const row=document.createElement("label"), box=document.createElement("input");
    const available=options.includes(item);
    box.type="checkbox";box.checked=saved.has(item);
    row.classList.toggle("warning",!available);
    row.append(box,document.createTextNode(item));
    box.onchange=()=>{
      if(box.checked)saved.add(item);else saved.delete(item);
      if(!available)row.remove();
      settings.cycleValues=rows.filter(v=>saved.has(v));
      send("setSettings",settings);refresh();
    };
    list.append(row);
  }
  list.scrollTop=scroll;
  refresh();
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
  const cycling=active==="cycle" && kind==="list";
  if(kind==="list" && (spec.length>=3||cycling)){
    const option=new Option(strings.cycle,"@cycle");option.dataset.cycle="yes";mode.add(option);
  }
  if(kind==="list")for(const choice of spec.slice(1))mode.add(new Option(choice,choice));
  let chosen=cycling ? "@cycle" : active ? ((numeric||text) && active===kind ? "fixed" : value) : "";
  if(active && !cycling && (!kind || active!==kind || ![...mode.options].some(o=>o.value===chosen))){
    const old=new Option(strings.unavailable+" ("+value+")","@unavailable");old.disabled=true;mode.add(old);chosen=old.value;
  }
  mode.value=chosen;
  if(active==="list" && kind==="list" && chosen==="@cycle")mode.selectedIndex=mode.options.length-spec.length+1+spec.slice(1).indexOf(value);
  drawCycle(cycling);
  num.hidden=!numeric || chosen!=="fixed";
  input.hidden=!text || chosen!=="fixed";
  if(text){
    input.maxLength=Number(spec[1]);input.setAttribute("aria-label",strings.fixed);
    if(document.activeElement!==input)input.value=value;
    input.setAttribute("aria-invalid",String(!value.trim() || new TextEncoder().encode(value).length>input.maxLength));
  }
  $("bounds").textContent=numeric && !num.hidden ? spec[1]+" – "+spec[2]+" · "+spec[3] : "";
  if(numeric){[num.min,num.max,num.step]=spec.slice(1);num.setAttribute("aria-label",strings.fixed);if(document.activeElement!==num)num.value=value;num.setAttribute("aria-invalid",String(!num.validity.valid));}
}
function savePreset(kind,value){
  if(kind!=="cycle")delete settings.cycleValues;
  settings.presetKind=kind;settings.presetValue=value;send("setSettings",settings);drawPreset();}
$("presetMode").onchange=()=>{
  const v=$("presetMode").value;
  if($("presetMode").selectedOptions[0]?.dataset.cycle){
    settings.cycleValues=settings.presetKind==="list" && spec.slice(1).includes(settings.presetValue)?[settings.presetValue]:[];
    return savePreset("cycle","");
  }
  if(!v)return savePreset("","");
  const kind=spec[0];savePreset(kind,(kind==="int"||kind==="real")?spec[1]:kind==="text"?"":v);
};
$("presetNumber").oninput=()=>{const n=$("presetNumber");savePreset(spec[0],n.value);};
$("presetText").oninput=()=>savePreset("text",$("presetText").value);
function assign(s){settings=s;send("setSettings",settings);selected();readSpec(true);}
function request(live=true){send("sendToPlugin",{id:stack.at(-1),query:$("query").value.trim(),offset:String(offset),token:String(++token),live:live?"yes":"no",localize:strings?"no":"yes"});}
function go(id){stack.push(id);offset=0;$("query").value="";request();}
function bind(r){if(group)return groupUI.add(r);assign({pageKey:r.pageKey,pageTitle:r.pageTitle,rowKey:r.rowKey,label:r.label,iconPath:r.path});}
function button(label,fn,cls){const b=document.createElement("button");b.type="button";b.textContent=label;b.className=cls;b.onclick=fn;return b;}
let lastView="",wasOnline=false;
function render(v){
  if(v.online && !wasOnline){if(group)groupUI.refresh();else readSpec(true);}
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
    if(group && !r.target && groupUI.member(r)){b.disabled=true;b.textContent="\u2713 "+r.label;}
    row.append(b);
    if(!group && r.target && r.rowKey && !r.ambiguous){const pick=button("↗",()=>bind(r),"assign");pick.title=strings.openMenu;pick.setAttribute("aria-label",pick.title);row.append(pick);}
    $("items").append(row);
  }
  $("items").scrollTop=0;
  $("range").textContent=v.count?(v.offset+1)+"–"+Math.min(v.offset+v.limit,v.count)+" / "+v.count:strings.noItems;
  $("prev").disabled=!v.offset;$("next").disabled=v.offset+v.limit>=v.count;
  $("prev").onclick=()=>{offset-=v.limit;request(false);};$("next").onclick=()=>{offset+=v.limit;request(false);};
}
window.connectElgatoStreamDeckSocket=(port,uuid,register,info,actionInfo)=>{
  const ai=JSON.parse(actionInfo);action=ai.action;group=action==="dev.kerosene.controls.group";document.body.classList.toggle("group",group);context=uuid;settings=ai.payload.settings||{};selected();
  ws=new WebSocket("ws://127.0.0.1:"+port);
  ws.onopen=()=>{ws.send(JSON.stringify({event:register,uuid}));request();timer=setInterval(()=>{if(!document.hidden && document.activeElement!==$("query") && !$("items").matches(":hover"))request(false);},15000);};
  ws.onmessage=e=>{const m=JSON.parse(e.data);if(m.event==="sendToPropertyInspector" && m.payload.request==="spec"){
      if(group){groupUI.reply(m.payload);return;}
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
        if(group){wasOnline=m.payload.view.online;groupUI.show(true);}else {selected();readSpec();}
      }
      if(strings)render(m.payload.view);
    }
    if(m.event==="didReceiveSettings"){
      const next=m.payload.settings||{};
      // An echoed save must not detach the objects edited by the visible rows.
      if(JSON.stringify(next)===JSON.stringify(settings))return;
      settings=next;
      if(group)groupUI.show();else {selected();readSpec();drawPreset();}
    }};
  ws.onclose=()=>clearInterval(timer);
};
$("caption").oninput=()=>{settings.caption=$("caption").value;if(group)groupUI.save();else send("setSettings",settings);};
let debounce;
$("query").oninput=()=>{clearTimeout(debounce);++token;offset=0;debounce=setTimeout(()=>request(false),120);};
$("back").onclick=()=>{if($("query").value)$("query").value="";else if(stack.length>1)stack.pop();offset=0;request();};
