"use strict";
// The inspector and menu browser are shared. Only the group action owns a step list.
const groupUI = (() => {
  const maxSteps=16;
  const specs=new Map(), pending=new Map();
  let seq=0, adding=false, last="";
  const id=s=>JSON.stringify([s.pageKey,s.pageTitle,s.rowKey]);
  const steps=()=>settings.steps||[];
  const member=r=>steps().some(s=>id(s)===id(r));
  function el(tag,cls,text) {
    const n=document.createElement(tag); n.className=cls;
    if(text!=null)n.textContent=text;
    return n;
  }
  function tool(symbol,name,fn,disabled=false) {
    const b=button(symbol,fn,"tool");
    b.disabled=disabled;b.title=name;b.setAttribute("aria-label",name);return b;
  }
  function save() {
    last=JSON.stringify(settings);
    send("setSettings",settings);
  }
  function loadSpec(s,force=false) {
    const k=id(s);
    if(!force && (specs.has(k)||pending.has(k)))return;
    const token="g"+(++seq);
    pending.set(k,token);
    send("sendToPlugin",{request:"spec",token,pageKey:s.pageKey,pageTitle:s.pageTitle,rowKey:s.rowKey});
  }
  function reply(p){
    const found=steps().find(s=>pending.get(id(s))===p.token);
    if(!found || !Array.isArray(p.spec))return;
    const key=id(found), next=p.spec;
    if(JSON.stringify(specs.get(key))===JSON.stringify(next))return;
    specs.set(key,next);
    const kind=next[0]||"";
    const initToggle=kind==="toggle" && !found.presetKind;
    if(initToggle) {
      found.presetKind="toggle";found.presetValue="on";
    }
    if(initToggle || found.rowType!==kind && (!found.presetKind||found.presetKind===kind)){
      found.rowType=kind;save();
    }
    const index=steps().indexOf(found);
    const row=$("steps").children[index];
    if(row && !row.contains(document.activeElement))row.replaceWith(stepRow(found,index));
    stateHint();
  }
  function edit(s,kind,value) {
    s.presetKind=kind;s.presetValue=value;
    save();
  }
  function valueEditor(s) {
    const spec=specs.get(id(s))||[], kind=spec[0]||s.rowType||s.presetKind||"";
    const wrap=el("div","step-value");
    const numeric=kind==="real" || kind==="int", text=kind==="text";
    const select=el("select","step-select");
    select.setAttribute("aria-label",s.label+" · "+strings.buttonValue);
    if(kind==="toggle"){
      select.add(new Option(strings.on,"on"));select.add(new Option(strings.off,"off"));
    }else{
      select.add(new Option(kind?strings.trainerDefault:strings.once,""));
      if(kind==="list")for(const v of spec.slice(1))select.add(new Option(v,v));
      if(numeric||text)select.add(new Option(strings.fixed,"fixed"));
    }
    const value=s.presetValue||"";
    let selected=s.presetKind ? (numeric||text ? "fixed":value) : (kind==="toggle"?"on":"");
    if(s.presetKind && (s.presetKind!==kind || ![...select.options].some(o=>o.value===selected))) {
      const bad=new Option(strings.unavailable+" ("+value+")","@invalid");bad.disabled=true;
      select.add(bad);selected=bad.value;
    }
    select.value=selected;
    if(kind==="toggle" && selected!=="@invalid")wrap.classList.add("toggle-value",selected);
    if(kind || s.presetKind)wrap.append(select);
    else wrap.append(el("small","one-shot",strings.once));
    select.onchange=()=>{
      const v=select.value;
      if(!v)edit(s,"","");
      else edit(s,kind,numeric?(spec[1]||"0"):text?"":v);
      const next=valueEditor(s);wrap.replaceWith(next);(next.querySelector("input")||next.querySelector("select"))?.focus();
    };
    if((numeric||text) && selected==="fixed"){
      const input=el("input","step-input");
      input.type=numeric?"number":"text";input.required=true;
      input.setAttribute("aria-label",s.label+" · "+strings.fixed);
      if(numeric && spec.length>=4)[input.min,input.max,input.step]=spec.slice(1);
      if(text)input.maxLength=Number(spec[1]||40);
      input.value=value;
      function validate(){
        const ok=numeric?input.validity.valid:
          !!input.value.trim() && new TextEncoder().encode(input.value).length<=input.maxLength;
        input.setAttribute("aria-invalid",String(!ok));
      }
      input.oninput=()=>{validate();edit(s,kind,input.value);};
      wrap.append(input);validate();
      if(numeric && spec.length>=4)wrap.append(el("small","limits",spec[1]+" – "+spec[2]+" · "+spec[3]));
    }
    return wrap;
  }
  function stepRow(s,index) {
    const row=el("li","step");
    const top=el("div","step-header");
    const name=el("div","step-name",s.label||s.rowKey);
    name.title=s.iconPath||s.pageTitle;
    const move=delta=>{
      const list=steps();list.splice(index,1);list.splice(index+delta,0,s);save();draw();
    };
    top.append(el("span","number",String(index+1)),name,
      tool("↑",strings.up,()=>move(-1),index===0),
      tool("↓",strings.down,()=>move(1),index===steps().length-1),
      tool("×",strings.remove,()=>{
        steps().splice(index,1);pending.delete(id(s));save();
        if(!steps().length)adding=true;
        draw();updatePicker();
      }));
    const hint=el("small","step-path",s.iconPath||s.pageTitle);
    const editor=valueEditor(s);
    if(editor.classList.contains("toggle-value")){
      top.insertBefore(editor,top.children[2]);
      row.append(top,hint);
    }else row.append(top,hint,editor);
    return row;
  }
  function draw(){
    const n=steps().length;
    $("steps").replaceChildren(...steps().map(stepRow));
    $("count").textContent=n+" / "+maxSteps;
    $("empty").hidden=n!==0;
    $("add").textContent=adding?strings.done:"+ "+strings.add;
    $("add").hidden=n===0 || n>=maxSteps;
    $("trainer").hidden=!adding || n>=maxSteps;
    $("modeHint").textContent=settings.mode==="switch"?strings.switchHint:strings.applyHint;
    $("groupList").hidden=n===0;
    $("groupList").classList.toggle("compact",adding);
    stateHint();
  }
  function stateHint(){
    const hasSwitch=steps().some(s=>s.rowType==="toggle"||s.presetKind==="toggle");
    $("legend").hidden=!hasSwitch || adding;
    $("groupMode").options[1].disabled=!hasSwitch && steps().length>0 && settings.mode!=="switch";
    $("modeHint").classList.toggle("needs-switch",!hasSwitch && settings.mode==="switch");
  }
  function updatePicker(){lastView="";request(false);}
  function add(r) {
    if(member(r) || steps().length>=maxSteps)return;
    const s={pageKey:r.pageKey,pageTitle:r.pageTitle,rowKey:r.rowKey,label:r.label,iconPath:r.path};
    if(r.kind==="toggle"){s.rowType="toggle";s.presetKind="toggle";s.presetValue="on";}
    if(!settings.steps)settings.steps=[];
    settings.steps.push(s);specs.delete(id(s));
    if(steps().length===maxSteps)adding=false;
    save();loadSpec(s,true);draw();updatePicker();
    $("groupList").scrollTop=$("groupList").scrollHeight;
  }
  function show(force=false) {
    if(!strings)return;
    if(!force && last===JSON.stringify(settings))return;
    last=JSON.stringify(settings);
    $("groupEditor").hidden=false;
    $("chosen").hidden=true;$("preset").hidden=true;
    $("captionlabel").hidden=false;
    if(document.activeElement!==$("caption"))$("caption").value=settings.caption||"";
    $("caption").placeholder=strings.group;
    $("modeLabel").textContent=strings.behavior;
    $("iconLabel").textContent=strings.symbol;
    $("groupMode").replaceChildren(new Option(strings.apply,"apply"),new Option(strings.switchMode,"switch"));
    $("groupMode").value=settings.mode==="switch"?"switch":"apply";
    $("groupMode").onchange=()=>{settings.mode=$("groupMode").value;save();draw();};
    const icons=["group","shield","wanted","focus","car","health","pin","world","person"];
    $("groupIcon").replaceChildren(...icons.map((v,i)=>new Option(strings.symbols.split("|")[i],v)));
    $("groupIcon").value=icons.includes(settings.icon)?settings.icon:"group";
    function icon(){ $("iconPreview").src="images/"+$("groupIcon").value+"@2x.png"; }
    icon();$("groupIcon").onchange=()=>{settings.icon=$("groupIcon").value;icon();save();};
    $("groupLabel").textContent=strings.steps;
    $("empty").textContent=strings.empty;
    $("legend").textContent=strings.legend;
    $("add").onclick=()=>{adding=!adding;draw();if(adding){request();$("query").focus();}};
    if(force||!steps().length)adding=!steps().length;
    steps().forEach(s=>loadSpec(s,force));draw();lastView="";
  }
  return {show,reply,add,member,save,refresh:()=>steps().forEach(s=>loadSpec(s,true))};
})();
