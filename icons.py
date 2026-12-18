"""Render the button icons and manifest assets. Requires Pillow."""
from pathlib import Path
from math import cos, sin, pi
from PIL import Image, ImageDraw

out = Path(__file__).parent / "dev.kerosene.controls.sdPlugin/images"
out.mkdir(exist_ok=True, parents=True)
# Each icon sits above the button title. Coordinates describe a glyph on a 32x32 grid.
shapes = {
"group":["l 3,10 16,3 29,10 16,17 3,10","l 3,16 16,23 29,16","l 3,22 16,29 29,22"],
"trainer": ["l 5,9 27,9","o 9,6 15,12","l 5,17 27,17","o 18,14 24,20","l 5,25 27,25","o 9,22 15,28"],
"wanted":["star"], "health":["l 16,27 5,16 4,11 6,7 11,6 16,10 21,6 26,7 28,11 27,16 16,27"],
"shield":["l 16,3 27,7 26,18 22,24 16,28 10,24 6,18 5,7 16,3","l 10,15 14,19 22,11"],
"strength":["l 4,12 4,20","l 8,8 8,24","l 12,10 12,22","l 12,16 20,16","l 20,10 20,22","l 24,8 24,24","l 28,12 28,20"],
"cardio":["l 2,17 9,17 12,10 16,25 20,6 23,17 30,17"],
"focus":["o 6,6 26,26","o 14,14 18,18","l 16,2 16,9","l 16,23 16,30","l 2,16 9,16","l 23,16 30,16"],
"car":["l 3,21 3,16 7,14 11,8 21,8 25,14 29,16 29,21 25,21","l 7,14 25,14","l 11,21 21,21","o 6,18 12,24","o 20,18 26,24"],
"fuel":["l 5,27 5,6 17,6 17,27","l 3,27 19,27","l 6,14 16,14","l 17,17 21,17 21,23 24,25 27,23 27,12 22,7"],
"pin":["l 16,28 8,18 6,13 7,8 11,5 16,4 21,5 25,8 26,13 24,18 16,28","o 12,9 20,17"],
"person":["o 11,4 21,14","l 5,27 6,22 10,18 22,18 26,22 27,27"],
"world":["o 3,3 29,29","o 10,3 22,29","l 4,16 28,16"],
"camera":["l 3,10 9,10 12,6 20,6 23,10 29,10 29,25 3,25 3,10","o 11,12 21,22"],

}
colors = {
    "group":"#80e5c7",
    "wanted":"#ffbd5b","shield":"#94d4ff","health":"#ff848f","cardio":"#ff848f","strength":"#eb9aff",
    "focus":"#eea1ff","fuel":"#e6bb67","car":"#76caff","pin":"#afe18b","world":"#9ddfc7","person":"#9fc9fa","camera":"#b3b0ff"
}
def render(name,size,palette=False):
    factor=4
    im=Image.new("RGBA",(size*factor,)*2)
    d=ImageDraw.Draw(im)
    fg=colors.get(name,"#72e9cc" if name=="trainer" else "#ffbd72")
    if palette:
        fg="#ffffff"
    else:
        d.rounded_rectangle((1,1,size*factor-2,size*factor-2),radius=size*factor*.12,fill="#151f29",outline="#36424f",width=max(2,size//26))
    width=size*factor*(.80 if palette else .62)
    top=size*factor*(.10 if palette else .035)
    def xy(x,y): return ((size*factor-width)/2+x*width/32,top+y*width/32)
    for shape in shapes[name]:
        if shape=="star":
            pts=[xy(16+cos(i*pi/5-pi/2)*(14 if i%2==0 else 6),16+sin(i*pi/5-pi/2)*(14 if i%2==0 else 6)) for i in range(10)]
            d.line(pts+[pts[0]],fill=fg,width=max(3,round(width*.066)),joint="curve");continue
        kind,*coords=shape.split()
        pts=[xy(*map(float,c.split(","))) for c in coords]
        stroke=max(3,round(width*.072))
        if kind=="o":d.ellipse(pts,outline=fg,width=stroke)
        elif kind=="p":d.polygon(pts,fill=fg)
        else:d.line(pts,fill=fg,width=stroke,joint="curve")
    return im.resize((size,size),Image.Resampling.LANCZOS)
for name in shapes:
    for size,suffix in [(72,""),(144,"@2x")]:
        render(name,size).save(out/(name+suffix+".png"))
# Two independent cues keep status legible on a small key and with colour-vision differences.
for name in shapes:
    for state, bg, accent in [("on",(18,49,39),"#87edb2"),("off",(53,30,34),"#ff9b9b"),("unknown",(39,43,49),"#ccd1d9"),("mixed",(59,43,21),"#ffcb71")]:
        im=render(name,288)
        pixels=im.load()
        for y in range(im.height):
            for x in range(im.width):
                red,green,blue,a=pixels[x,y]
                if (red,green,blue)==(21,31,41):pixels[x,y]=(*bg,a)
        d=ImageDraw.Draw(im)
        d.ellipse((211,10,277,76),fill=(*bg,255),outline=accent,width=5)
        if state=="on": d.line([(224,44),(238,57),(262,28)],fill=accent,width=8,joint="curve")
        elif state=="off": d.line([(226,43),(262,43)],fill=accent,width=8)
        elif state=="mixed":d.pieslice((224,23,264,63),90,270,fill=accent)
        else:
            d.arc((230,22,257,46),177,366,fill=accent,width=6)
            d.line([(256,38),(243,48),(243,52)],fill=accent,width=6)
            d.ellipse((240,57,246,63),fill=accent)
        im.resize((144,144),Image.Resampling.LANCZOS).save(out/(name+"-"+state+"@2x.png"))
for name,source,size,palette in [("plugin","trainer",256,False),("category","trainer",28,True),("trainer-action","trainer",20,True),("group-action","group",20,True)]:
    for scale,suffix in [(1,""),(2,"@2x")]:
        render(source,size*scale,palette).save(out/(name+suffix+".png"))
