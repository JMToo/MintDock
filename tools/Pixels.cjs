// Artwork for the launcher, drawn directly on an integer grid. Run with Node 22.2+.
// No network or third party packages.
const fs=require('node:fs'),path=require('node:path'),zlib=require('node:zlib');
const target=path.resolve(__dirname,'../src/Art');
fs.mkdirSync(target,{recursive:true});
let w,h,pix,seed=139;
function paper(width,height){w=width;h=height;pix=new Uint32Array(w*h)}
function rand(n){seed=(Math.imul(seed,1664525)+1013904223)>>>0;return Math.floor((seed/4294967296)*n)}
const i32=n=>{let b=Buffer.alloc(4);b.writeUInt32BE(n);return b};
function chunk(id,data){const d=Buffer.concat([Buffer.from(id),data]);return Buffer.concat([i32(data.length),d,i32(zlib.crc32(d))])}
function save(name,scale=1){
 const raw=Buffer.alloc((w*scale*4+1)*h*scale);
 let a=0;
 for(let y=0;y<h*scale;y++){
   a++;
   for(let x=0;x<w*scale;x++){const c=pix[Math.floor(y/scale)*w+Math.floor(x/scale)];raw[a++]=c>>16;raw[a++]=c>>8;raw[a++]=c;raw[a++]=c>>>24}
 }
 const file=Buffer.concat([Buffer.from('89504e470d0a1a0a','hex'),chunk('IHDR',Buffer.concat([i32(w*scale),i32(h*scale),Buffer.from([8,6,0,0,0])])),chunk('IDAT',zlib.deflateSync(raw,{level:9})),chunk('IEND',Buffer.alloc(0))]);
 fs.writeFileSync(path.join(target,name+'.png'),file);
}
function dot(x,y,c){x=Math.round(x);y=Math.round(y);if(x>=0&&x<w&&y>=0&&y<h)pix[y*w+x]=0xff000000|c}
function rect(x,y,s,t,c){for(let j=0;j<t;j++)for(let i=0;i<s;i++)dot(x+i,y+j,c)}
function line(x,y,a,b,c){const n=Math.max(Math.abs(x-a),Math.abs(y-b),1);for(let i=0;i<=n;i++)dot(x+i*(a-x)/n,y+i*(b-y)/n,c)}
function disk(x,y,r,c,s=r){for(let j=-s;j<=s;j++){let i=Math.floor(r*Math.sqrt(1-j*j/(s*s)));rect(x-i,y+j,i*2+1,1,c)}}
function mix(a,b,t){t=Math.max(0,Math.min(1,t));let v=0;for(let i=0;i<=16;i+=8)v|=Math.round(((a>>i)&255)*(1-t)+((b>>i)&255)*t)<<i;return v}
function ramp(stops,y){for(let i=1;i<stops.length;i++){let [z,a]=stops[i-1],[k,b]=stops[i];if(y<=k)return mix(a,b,(y-z)/(k-z))}return stops.at(-1)[1]}
function star(x,y,r,c){rect(x-r,y,r*2+1,1,c);rect(x,y-r,1,2*r+1,c);dot(x,y,0xfffee6)}
function stamp(x0,y0,rows,pal){rows.forEach((s,y)=>[...s].forEach((ch,x)=>{if(ch in pal)dot(x+x0,y+y0,pal[ch])}))}
paper(430,94);
const sx=282,sy=49;
for(let y=0;y<h;y++)for(let x=0;x<w;x++){
 const s=Math.floor(y/2)*2;
 const sky=ramp([[0,0x151e4b],[12,0x3e428d],[25,0x8459bc],[36,0xee7aa0],[45,0xffaf7b],[56,0xffe392]],s);
 const halo=Math.max(0,1-Math.hypot((x-sx)*.43,y-sy)/49);
 let c=mix(sky,0xffce68,halo*halo*.94);
 dot(x,y,mix(0x121932,c,Math.min(1,(x+40)/263)));
}
for(let n=0;n<125;n++){let x=rand(w),y=rand(x<145?53:29);dot(x,y,mix(pix[y*w+x],0xfff0da,.25+rand(56)/100))}
for(let [x,y,r] of [[15,19,1],[147,16,2],[77,12,1],[187,8,1],[221,15,2],[391,8,1],[343,6,1],[164,36,1],[308,19,1],[22,62,1],[130,53,1]])star(x,y,r,0xffeab3)
for(let [x,y,n] of [[194,20,24],[263,11,14],[97,19,10]]) {
 for(let i=0;i<n;i++)dot(x+i,y-Math.round(i*.43),mix(0xffedb5,0x6455ae,i/n));
 star(x,y,1,0xffffd6)
}
function cloud(x,y,length,size,a,b,shade){
 let k=rand(20);
 for(let i=0;i<length;i++){
   let t=i/length, v=Math.pow(Math.sin(Math.PI*t),1.6);
   let z=Math.round(size*v*(.75+.17*Math.sin(t*16+k)+.12*Math.cos(k+t*39))+.26*(rand(3)-1));
   if(z<=0)continue;
   rect(x+i,y-z,1,z,shade);
   rect(x+i,y-z,1,Math.min(z,1+(z>6?1:0)),b);
   if(z>3&&i%8<6)dot(x+i,y-z,a);
 }
 for(let i=0;i<6;i++)rect(x+rand(length)-3,y+rand(4),1+rand(14),1,b)
}
cloud(105,35,89,13,0xa681c3,0x935ca8,0x563e91);
cloud(153,43,82,9,0xffc48f,0xee88a6,0xa1599c);
cloud(209,32,55,6,0xffcb98,0xffab9b,0xdf7eab);
cloud(303,38,77,11,0xffcc92,0xffaca2,0xd3659f);
cloud(333,30,133,16,0xe89bb3,0xc680c0,0x814da0);
cloud(376,48,75,8,0xffce9e,0xffa180,0xba6596);
for(let r=23;r>13;r--)for(let y=sy-r;y<=sy+r;y++)for(let x=sx-r;x<=sx+r;x++)
 if(Math.hypot(x-sx,y-sy)<r)dot(x,y,mix(pix[y*w+x],0xffeb9b,.073));
disk(sx,sy,13,0xfff7be);
for(let y=50;y<63;y+=4)rect(sx-13,y,27,1,0xffd074);
for(let n=0;n<24;n++){
 let l=rand(32)+3;
 let x=197+rand(186),y=39+rand(16);
 if(Math.abs(x+l/2-sx)>17)rect(x,y,l,1,y<46?0xffbe90:0xffdd94)
}
function hills(points,col,lit,noise,base=78){
 for(let k=1;k<points.length;k++){
  const [x0,y0]=points[k-1],[x1,y1]=points[k];
  for(let x=x0;x<x1;x++){
   let u=(x-x0)/(x1-x0),y=Math.round(y0+(y1-y0)*u)+rand(noise);
   rect(x,y,1,base-y,col);
   if((x<sx)===(y1>y0))rect(x,y,1,Math.min(base-y,1+rand(2)+Math.round(Math.sin(u*3.14)*3)),lit);
  }
 }
}
hills([[0,42],[125,36],[164,44],[192,34],[211,51],[230,40],[245,49],[253,47],[270,56],[280,58],[292,55],[309,45],[317,48],[342,33],[366,48],[391,36],[430,51]],0xaf619e,0xe98896,2);
hills([[0,52],[118,46],[133,37],[165,48],[182,43],[204,55],[219,48],[233,55],[249,52],[263,60],[288,62],[301,57],[318,53],[335,48],[349,49],[365,44],[389,56],[430,45]],0x68498f,0x985794,2);
hills([[0,43],[118,60],[146,44],[166,55],[185,54],[198,58],[208,53],[218,57],[238,61],[265,63],[283,64],[304,62],[345,53],[375,59],[403,39],[430,44]],0x403870,0x674487,2);
for(let n=0;n<61;n++){
 let x=185+rand(63),y=60+rand(3);if(rand(4)<2)rect(x,y,1+rand(2),1,0xffbf7c)
}
for(let y=63;y<94;y++){
 let c=ramp([[63,0xe28bad],[67,0x9064ac],[78,0x434d98],[94,0x1d315d]],y);
 for(let x=0;x<w;x++)dot(x,y,mix(c,0xff9e8d,.45*Math.exp(-Math.abs(x-sx)/22)));
 for(let j=0;j<20;j++){
  let x=162+rand(210);rect(x,y,1+rand(10),1,mix(c,j%2?0xffaca6:0x263571,.33))
 }
 let v=6+(y-63)*.68;
 for(let j=0;j<7;j++){
  let x=sx+rand(2*v)-v;
  rect(x,y,rand(6)+1,1,Math.abs(x-sx)<v*.55?0xffe897:0xffae80)
 }
}
function pine(x,y,n,base,shade,rim){
 rect(x,y-n,1,n,base);
 for(let z=2;z<n*.91;z++){
   const k=Math.round(z*.25*(.72+(z%4)/10));
   const b=y-n+z;
   rect(x-k,b,2*k+1,1,base);
   if(z%5!==1)rect(x-k,b,Math.min(k,1+rand(3)),1,shade);
   if(z%4===0||z%5===3)dot(x+(x<sx?k:-k),b,rim);
 }
 rect(x,y-n-1,1,2,rim)
}
for(let x=0;x<240;x+=3+rand(4)){
 let y=66+Math.round(x/35+Math.sin(x*.08)*3),size=(245-x)*.24;
 pine(x,y,Math.round(4+rand(10)+size),0x212755,0x36336c,0x754685);
 rect(x-3,y-3,8,20,0x242856)
}
function ridge(cx,dx,y,n,c1,c2){
 for(let x=cx-dx;x<=cx+dx;x++){
  let t=(x-cx)/dx,f=y+Math.round(t*t*n)+rand(2);
  rect(x,f,1,h-f,c1);rect(x,f,1,2,c2)
 }
}
ridge(373,70,62,20,0x202449,0x975378);
for(let i=0;i<400;i++){const x=310+rand(120),y=64+rand(24);if(pix[y*w+x]===0xff202449)rect(x,y,rand(6)+1,1,rand(2)?0x312c5a:0x482f5a)}
for(let x=372;x<438;x+=4)pine(x,66+rand(5),14+rand(15),0x23254c,0x43336e,0xaa5879);
for(let x=320;x<339;x+=5)pine(x,69,6+rand(8),0x27254e,0x513061,0xf89276);
// The signal tower, lantern room, watch house and garden fence.
const ink=0x241e44;
for(let y=31;y<66;y++){
 let v=Math.floor((y-28)/12)+4;
 let c=(y>=40&&y<46||y>=56&&y<61)?[0xff9967,0xf25453,0x922d53]:[0xffedab,0xffbd90,0xac6b85];
 rect(353-v,y,2*v+1,1,ink);rect(354-v,y,v+1,1,c[1]);rect(354-v,y,3,1,c[0]);rect(355,y,v-2,1,c[2])
}
for(let y of [35,48]){rect(351,y,3,5,ink);rect(351,y+1,2,3,0xffab60)}
rect(345,29,17,3,ink);rect(346,30,15,1,0xc94253);rect(349,22,10,7,ink);
rect(350,23,7,5,0xffcd61);rect(351,24,4,4,0xffffcb);rect(356,23,1,5,0xf57b51);
for(let i=0;i<6;i++){rect(352-i,17+i,3+2*i,1,ink);if(i>0)rect(353-i,17+i,i+1,1,i<3?0xffac68:0xed4858)}
rect(353,11,1,7,ink);rect(354,11,6,3,0xff625d);rect(359,12,3,2,0xd94462);dot(353,10,0xffe084);
for(let x=345;x<=361;x+=4)rect(x,26,1,3,ink);
rect(345,26,5,1,ink);rect(358,26,4,1,ink);
for(let x=312;x<350;x++){
 let v=Math.round((350-x)*.12);for(let y=25-v;y<=25+v;y++)dot(x,y,mix(pix[y*w+x],0xffec99,(x-311)/95))
}
rect(360,46,19,19,ink);rect(361,51,17,12,0xbb6a75);rect(362,51,10,12,0xffbb7a);
rect(373,41,3,7,ink);
for(let i=0;i<9;i++){
 rect(365-i,44+i,10+i*2,1,ink);if(i>0)rect(366-i,44+i,8+i*2,1,i%3===0?0xc33855:0xf45853);
 rect(366-i,44+i,5,1,0xff9161)
}
rect(356,52,27,2,ink);
for(let x of [362,368,374]){rect(x,55,4,6,ink);rect(x+1,56,2,4,0xffda73);dot(x+1,56,0xfffbb1)}
for(let x=331;x<347;x+=4){rect(x,61,1,6,ink);rect(x,61,1,2,0xffc189)}
rect(331,63,16,1,ink);
for(let x of [330,347,370,381,389,396]){rect(x,62,1,2,0xffc583);dot(x,62,0xffefb4)}
for(let [x,y] of [[248,30],[256,34],[300,38],[306,34],[315,32],[245,36]]){
  line(x-2,y-1,x,y+1,0x58356b);line(x,y+1,x+2,y,0x58356b)
}
for(let x of [400,419,392,410,425,385,432])pine(x,85,32+rand(27),0x131936,0x28275a,0x775183);
for(let x=0;x<192;x+=6)pine(x,83,22+rand(25),0x161b40,0x262658,0x664178);
for(let x=182;x<227;x+=7)pine(x,86,14+rand(16),0x191c3c,0x262454,0x624070);
for(let x=0;x<w;x++){
 let y=78+Math.round(10*Math.cos((x-280)*.022)+Math.sin(x*.068)*2)+rand(2);
 rect(x,y,1,94-y,0x10142b);
 rect(x,y-rand(3),1,rand(5)+1,rand(3)?0x2d3463:0x3b4979);
 if(rand(5)===0)line(x,y+1,x-2,y-rand(6),0x5d528b);
 if(rand(8)===0){let color=[0xf67a9a,0xffce7d,0x8790fc,0xda95ed][rand(4)];dot(x,y-2,color);dot(x+1,y-2,color);dot(x,y-3,0xffd79c)}
}
for(let n=0;n<150;n++){let x=rand(w),y=73+rand(20);if(pix[y*w+x]===0xff10142b)rect(x,y,rand(4)+1,1,rand(4)?0x181e3b:0x293259)}
for(let y=0;y<h;y++)for(let x=0;x<229;x++){
 let k=Math.min(1,(229-x)/89)*(.47+.46*Math.exp(-Math.pow((y-48)/25,2)));
 dot(x,y,mix(pix[y*w+x],0x101630,k))
}
for(let [x,y,r] of [[13,13,1],[33,9,1],[86,18,1],[146,14,2],[164,51,1],[20,60,1],[172,71,1],[152,80,1],[98,77,1],[290,70,1],[371,76,1]])star(x,y,r,0xffeaa5);
for(let i=0;i<64;i++){let x=rand(196),y=rand(h);if(y<21||y>69||x>148)dot(x,y,0x8981c8)}
save('Cape');

// Letterforms are indexed in 10-pixel rows for hard-edged fractional scale rendering.
const glyphs={
 P:['#######.','########','##....##','##....##','########','#######.','##......','##......','##......','##......'],
 o:['.......','.......','.......','.#####.','#######','##...##','##...##','##...##','#######','.#####.'],
 k:['##.....','##.....','##.....','##..###','##.###.','#####..','#####..','##.###.','##..###','##...##'],
 e:['.......','.......','.......','.#####.','#######','##...##','#######','##.....','######.','.#####.'],
 "'":['.##','.##','##.','#..'],
 C:['.######.','########','##....##','##......','##......','##......','##......','##....##','########','.######.'],
 a:['.......','.......','.......','.#####.','.######','.....##','.######','##...##','#######','.###.##'],
 t:['......','.##...','.##...','######','######','.##...','.##...','.##...','.#####','..####'],
 c:['.......','.......','.......','.#####.','#######','##...##','##.....','##...##','#######','.#####.'],
 h:['##.....','##.....','##.....','######.','#######','##...##','##...##','##...##','##...##','##...##']
};
paper(80,16);
let letters=[],pen=2;
[..."Poke'Catch"].forEach((ch,i)=>{
 let glyph=glyphs[ch];
 glyph.forEach((s,y)=>[...s].forEach((ch,x)=>{if(ch==='')return;if(ch==='#')letters.push([x+pen,y+2,i>=5])}));
 pen+=glyph[0].length+1;
});
for(let [x,y] of letters)rect(x-2,y-2,5,7,0x0d1029);
for(let [x,y] of letters)rect(x-1,y-1,3,5,0x241d49);
for(let [x,y,gold] of letters)dot(x,y+1,gold?0xa64c24:0x716ac1);
for(let [x,y,gold] of letters)dot(x,y,gold?(y<5?0xffef92:y<10?0xffd350:0xffae38):(y<8?0xfffefa:0xd9ddff));
save('Title');
// Tiny original collectible avatars.
function avatar(name,rows,colors){
 paper(26,26);let off=Math.floor((26-Math.max(...rows.map(s=>s.length)))/2);
 stamp(off,Math.floor((26-rows.length)/2),rows,{x:0x14162c,w:0xfff9cd,k:0x1e1e36,p:0xff9f9e,...colors});save(name)
}
avatar('Buddy0',[
'               xxxxx  ',
'  xxxx      xxxaaabx  ',
'  xaaaxx   xaaaabbx   ',
'  xbaaaax xaaabbbx    ',
'   xbbbaaxabbbxxx     ',
'    xxxbbxbbxx        ',
'       xxbbx          ',
'     xxxbbbbxxxx      ',
'   xxaaaaaaabbbbxx    ',
'  xawwaaaaaaaabbbbx   ',
' xawaaaaaaabbbbbaabx  ',
' xaaabcccaabcccaaabx  ',
' xabccccccccccccbabx  ',
'xbaccwkkcccccwkkccbbx ',
'xbacckkkccccckkkccbdx ',
'xbacckkkccccckkkccbdx ',
' xccppccckkkcccppcdx  ',
' xbdccccccccccccdddx  ',
'  xbddccccccccdddbx   ',
'   xxdbbbbbbbbbdxx    ',
'  xbbxxxxddxxxxbbbx   ',
'  xxx    xx    xxxx   '],{a:0x9efeac,b:0x3fca95,c:0xffedb5,d:0x289178});
avatar('Buddy1',[
'           xx         ',
'          xax         ',
'         xaabx        ',
'     xx xaaabxx  xxx  ',
'    xaxxaaabbx xxabx  ',
'    xbaaaaabbxxaabbx  ',
'  xxbaaaaabaaaabbbx   ',
'  xbaaaabbaaaabbbbx   ',
'  xbabbbbbbbbbbbxx    ',
'   xbbbbbbbbbbbbbxx   ',
'  xbbbaabbbbbaabbbx   ',
' xbbbaaaabbbaaaabbcx  ',
' xbbawkkawwwawkkaacx  ',
'xbbawkkkwwwwwkkkwwcx  ',
'xcbwwkkkwwwwwkkkwwcx  ',
'xcbwppwwwdddwwppwwcx  ',
' xcwwwdddddddwwwwcx   ',
'  xccwwwdddwwwwccx    ',
'   xxccwwwwwcccxx     ',
'   xddxxxxxxxdddx     ',
'   xxx       xxxx     '],{a:0xffdd66,b:0xff8a4c,c:0xe5554a,d:0xfea640});
for (const [i,colors] of [[2,[0x97e9ff,0x4ab4fc,0x3972bc]],[3,[0xe0baff,0xb289f6,0x815abe]],[4,[0xffb3d2,0xf476a2,0xce4b87]],[5,[0xfff490,0xf7c951,0xf08c34]]]) {
 let crowns=[
 ['         xx         ','        xaax        ','       xaaaax       ','      xaaabbbx      ','     xaaabbbbbx     '],
 ['                    ',' xxxxx        xxxxx ',' xbaabxx    xxbaabx ','  xbbaabxxxxbaabbx  ','   xbbbaaaabbbbbx   '],
 ['       xxx  xxx     ','      xaaaxxaaaax   ','     xaaabbbbaaax   ','      xbbbaaabbx    ','        xbaabx      '],
 ['         xx         ','  xx    xaax    xx  ','  xax  xaaaax  xax  ','  xabxxaabbaaxxbax  ','  xbaaaabbbbaaaabx  ']
 ][i-2];
 avatar('Buddy'+i,[...crowns,
 '    xxaaaaaaaaaxx   ',
 '   xaawwaaaaaaaabx  ',
 '  xaawaaaaaaaaaabx  ',
 '  xaaaaabbbbaaabbx  ',
 ' xaaabbaaaaabaabbbx ',
 ' xaawkkkaaaaakkkabx ',
 ' xbaakkkbaaaakkkabx ',
 ' xbabkkkaaaaakkkbbx ',
 ' xbbppaaaakaaappbbx ',
 '  xbbbbwwwwwwbbbbx  ',
 '   xcccwwwwwwcccx   ',
 '    xccccccccccx    ',
 '    xbbxxxxxxbbx    ',
 '    xxx      xxx    '], {a:colors[0],b:colors[1],c:colors[2]});
}
paper(32,32);
for(let y=0;y<32;y++)for(let x=0;x<32;x++)if(Math.hypot(Math.max(0,Math.abs(x-15.5)-8),Math.max(0,Math.abs(y-15.5)-8))<7.5)dot(x,y,mix(0x443175,0x21214a,y/31));
stamp(3,3,[
'                        ww',
'             xx        wtw',
'             xx         w ',
'            xwwx          ',
'            xwwx    xx    ',
'    xx     xwttwx xxx     ',
'      xx   xwttwx   x     ',
'          xwttttwx        ',
'         xwttttttwx       ',
'       xxwtttxxtttwxx     ',
'     xxwtttxxxxxttttwxx   ',
'  xxxwttttxxwwwxxtttttwxxx',
'xxwwtttttxxwwwwwwxttttttww',
'  xxxqttttxxwwwxxtttttqxxx',
'     xxqtttxxxxxttttqxx   ',
'       xxqtttxxtttqxx     ',
'         xqttttttqx       ',
'          xqttttqx        ',
'   ww      xqttqx         ',
'  wttw     xqttqx    xx   ',
'   ww       xqqx       x  ',
'            xqqx          ',
'             xx           ',
'             xx           '
],{w:0xfff6d5,t:0xffd556,q:0xff934b,x:0x17152c});
save('Compass');
