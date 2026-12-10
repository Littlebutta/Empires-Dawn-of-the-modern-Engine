# Draws OpenEDMW's own launcher icon: a blue swallowtail banner with a gold rim and a gold crown.
from PIL import Image, ImageDraw, ImageFilter
S=1024
im=Image.new('RGBA',(S,S),(0,0,0,0)); d=ImageDraw.Draw(im)
def banner(inset):
    l,r,t=210+inset,814-inset,120+inset
    bottom=930-inset; notch=700+inset*0.6
    return [(l,t),(r,t),(r,bottom),((l+r)/2,notch),(l,bottom)]
# drop shadow
sh=Image.new('RGBA',(S,S),(0,0,0,0)); ImageDraw.Draw(sh).polygon([(x+24,y+24) for x,y in banner(0)],fill=(0,0,0,150))
im.alpha_composite(sh.filter(ImageFilter.GaussianBlur(18)))
d=ImageDraw.Draw(im)
d.polygon(banner(0),fill=(40,24,6,255))          # dark outline
d.polygon(banner(18),fill=(232,186,40,255))      # gold rim
d.polygon(banner(52),fill=(20,52,150,255))       # blue cloth
# cloth shading: lighter band left, darker right
shade=Image.new('RGBA',(S,S),(0,0,0,0)); sd=ImageDraw.Draw(shade)
for i in range(60):
    x=262+i*8.3; a=int(70*(1-abs(i-18)/42))
    sd.rectangle([x,172,x+8.3,900],fill=(120,170,255,max(a,0)) if i<30 else (0,0,30,min(90,(i-30)*4)))
mask=Image.new('L',(S,S),0); ImageDraw.Draw(mask).polygon(banner(52),fill=255)
im.paste(Image.alpha_composite(im,shade),(0,0),mask)
d=ImageDraw.Draw(im)
# pole bar at the top
d.rounded_rectangle([150,82,874,150],radius=30,fill=(40,24,6,255))
d.rounded_rectangle([166,94,858,138],radius=22,fill=(214,168,34,255))
for cx in (166,858): d.ellipse([cx-46,70,cx+46,162],fill=(40,24,6,255)); d.ellipse([cx-32,84,cx+32,148],fill=(240,200,60,255))
# crown
cx,base=512,600
crown=[(cx-200,base),(cx-230,330),(cx-110,450),(cx,280),(cx+110,450),(cx+230,330),(cx+200,base)]
d.polygon([(x,y+14) for x,y in crown],fill=(40,24,6,255))
d.polygon(crown,fill=(250,206,60,255),outline=(60,36,8,255),width=14)
d.rectangle([cx-205,base-20,cx+205,base+60],fill=(250,206,60,255),outline=(60,36,8,255),width=14)
d.polygon([(cx,300),(cx+95,455),(cx+20,560),(cx,560)],fill=(214,160,30,255))
for x,y,r in ((cx-230,330,34),(cx,280,38),(cx+230,330,34)):
    d.ellipse([x-r,y-r,x+r,y+r],fill=(255,236,140,255),outline=(60,36,8,255),width=12)
for x in (cx-120,cx,cx+120):
    d.ellipse([x-30,base-10,x+30,base+50],fill=(200,30,40,255),outline=(60,36,8,255),width=8)
im.save('./icon1024.png')
sizes=[(256,256),(128,128),(64,64),(48,48),(32,32),(24,24),(16,16)]
im.resize((256,256),Image.LANCZOS).save('./OpenEDMW.ico',sizes=sizes)
im.resize((256,256),Image.LANCZOS).save('./icon256.png')
big=Image.new('RGBA',(512,256),(60,60,60,255)); big.alpha_composite(im.resize((256,256),Image.LANCZOS)); big.alpha_composite(im.resize((32,32),Image.LANCZOS).resize((128,128),Image.NEAREST),(320,64)); big.save('./preview.png')
