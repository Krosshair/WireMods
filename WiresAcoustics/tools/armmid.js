// Middle of a crossbow's arms, from its mesh file.
// Stock = the mesh's longest axis, arms = the wider of the other two. Each arm is cut halfway
// between the stock's centre line and its tip. Along the stock, the crossings at that cut fall into
// runs: the arm itself (a tube, the most crossings), the string, decorations such as spikes.
// Only crossings in front of the arm tips count (the string runs back from them). The longest
// run without a gap over 2 cm is the arm. Both arms' points are averaged and put on
// the centre line.
// usage: node armmid.js mesh.asset [out.png]
const fs=require('fs'),zlib=require('zlib');const t=fs.readFileSync(process.argv[2],'utf8');
const vc=+t.match(/m_VertexCount: (\d+)/)[1];const b=Buffer.from(t.match(/_typelessdata: ([0-9a-f]+)/)[1],'hex');const st=b.length/vc;
const P=[];for(let i=0;i<vc;i++)P.push([0,1,2].map(k=>b.readFloatLE(i*st+k*4)));
const ib=Buffer.from(t.match(/m_IndexBuffer: ([0-9a-f]+)/)[1],'hex');const fm=+t.match(/m_IndexFormat: (\d)/)[1];
const I=[];for(let i=0;i<ib.length;i+=fm?4:2)I.push(fm?ib.readUInt32LE(i):ib.readUInt16LE(i));
const lo=[0,1,2].map(k=>Math.min(...P.map(p=>p[k]))),hi=[0,1,2].map(k=>Math.max(...P.map(p=>p[k])));const sp=hi.map((h,k)=>h-lo[k]);
const S=sp.indexOf(Math.max(...sp));const o=[0,1,2].filter(k=>k!==S);const A=sp[o[0]]>=sp[o[1]]?o[0]:o[1];const D=3-S-A;
const c=(lo[A]+hi[A])/2,h=sp[A]/2;
// the string runs from the tips backwards (or straight across them): only crossings in front of the tips
const tips=P.filter(p=>Math.abs(p[A]-c)>=0.98*h);const tipS=Math.max(...tips.map(p=>p[S]));
const cuts={'-1':[],'1':[]};
for(let i=0;i+2<I.length;i+=3)for(const [u,v] of [[I[i],I[i+1]],[I[i+1],I[i+2]],[I[i+2],I[i]]]){const p=P[u],q=P[v];if(!p||!q)continue;
 for(const side of [-1,1]){const x=c+side*h/2;if((p[A]-x)*(q[A]-x)>0||p[A]===q[A])continue;const f=(x-p[A])/(q[A]-p[A]);const r=p.map((e,k)=>e+f*(q[k]-e));if(r[S]>tipS)cuts[side].push(r);}}
const best={};
for(const k of [-1,1]){const r=cuts[k].sort((a,b2)=>a[S]-b2[S]);const runs=[];let cur=[];
 for(const p of r){if(cur.length&&p[S]-cur[cur.length-1][S]>0.02){runs.push(cur);cur=[];}cur.push(p);}runs.push(cur);
 const big=runs.sort((a,b2)=>b2.length-a.length)[0];best[k]=[0,1,2].map(j=>big.reduce((s2,p)=>s2+p[j],0)/big.length);}
const pt=[0,0,0];for(let k=0;k<3;k++)pt[k]=(best[-1][k]+best[1][k])/2;pt[A]=c;
const name=(t.match(/m_Name: (.*)/)||[])[1];
console.log(name+' '+vc+' '+pt.map(v=>v.toFixed(4)).join(' ')+'  (cut points '+best[-1][S].toFixed(3)+' / '+best[1][S].toFixed(3)+', '+process.argv[2].split('/').slice(-2).join('/')+')');
if(process.argv[3]){const W=900,H=450,img=Buffer.alloc(W*H*3,255);const sc=400/Math.max(...sp);
 const marks=[[pt,[20,60,230]],[best[-1],[230,20,20]],[best[1],[230,20,20]]];
 function view(ox,u,v,d){const Z=new Float32Array(W*H).fill(-1e9);const pr=p=>[ox+225+(p[u]-(lo[u]+hi[u])/2)*sc,430-(p[v]-lo[v])*sc,p[d]];
  for(let i=0;i+2<I.length;i+=3){const [a,bb,cc]=[P[I[i]],P[I[i+1]],P[I[i+2]]];if(!a||!bb||!cc)continue;const e1=bb.map((e,k)=>e-a[k]),e2=cc.map((e,k)=>e-a[k]);const n=[e1[1]*e2[2]-e1[2]*e2[1],e1[2]*e2[0]-e1[0]*e2[2],e1[0]*e2[1]-e1[1]*e2[0]];const sh=Math.round(90+140*Math.abs(n[d]/(Math.hypot(...n)||1)));
   const X=pr(a),Y=pr(bb),C=pr(cc);const den=(Y[1]-C[1])*(X[0]-C[0])+(C[0]-Y[0])*(X[1]-C[1]);if(Math.abs(den)<1e-9)continue;
   for(let y=Math.max(0,Math.floor(Math.min(X[1],Y[1],C[1])));y<=Math.min(H-1,Math.ceil(Math.max(X[1],Y[1],C[1])));y++)for(let x=Math.max(0,Math.floor(Math.min(X[0],Y[0],C[0])));x<=Math.min(W-1,Math.ceil(Math.max(X[0],Y[0],C[0])));x++){
    const w1=((Y[1]-C[1])*(x-C[0])+(C[0]-Y[0])*(y-C[1]))/den,w2=((C[1]-X[1])*(x-C[0])+(X[0]-C[0])*(y-C[1]))/den,w3=1-w1-w2;if(w1<0||w2<0||w3<0)continue;const z=w1*X[2]+w2*Y[2]+w3*C[2];if(z<Z[y*W+x])continue;Z[y*W+x]=z;const q=(y*W+x)*3;img[q]=img[q+1]=img[q+2]=sh;}}
  for(const [m,col] of marks){const Q=pr(m);for(let y=-6;y<=6;y++)for(let x=-6;x<=6;x++)if(x*x+y*y<=36){const X=Math.round(Q[0]+x),Y=Math.round(Q[1]+y);if(X>=0&&X<W&&Y>=0&&Y<H){const q=(Y*W+X)*3;img[q]=col[0];img[q+1]=col[1];img[q+2]=col[2];}}}}
 view(0,A,S,D);view(450,D,S,A);
 const raw=Buffer.alloc((W*3+1)*H);for(let y=0;y<H;y++)img.copy(raw,y*(W*3+1)+1,y*W*3,(y+1)*W*3);
 const crc=b=>{let c=0xffffffff;for(const n of b){c^=n;for(let k=0;k<8;k++)c=c&1?0xedb88320^(c>>>1):c>>>1;}return (c^0xffffffff)>>>0};
 const ch=(t,d)=>{const l=Buffer.alloc(4);l.writeUInt32BE(d.length);const td=Buffer.concat([Buffer.from(t),d]);const c=Buffer.alloc(4);c.writeUInt32BE(crc(td));return Buffer.concat([l,td,c])};
 const hd=Buffer.alloc(13);hd.writeUInt32BE(W,0);hd.writeUInt32BE(H,4);hd[8]=8;hd[9]=2;
 fs.writeFileSync(process.argv[3],Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),ch('IHDR',hd),ch('IDAT',zlib.deflateSync(raw)),ch('IEND',Buffer.alloc(0))]));}
