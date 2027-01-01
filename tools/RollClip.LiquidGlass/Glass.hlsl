// Scene coordinates in physical pixels. Linear RGB until final SDR encode.
cbuffer Scene : register(b0) {
    float seconds, gridMode, hover, slider;
    float4 leftFace, centerFace, rightFace, rail;
}
Texture2D<float4> source : register(t0);
Texture2D<float4> soft : register(t1);
Texture2D<float4> wide : register(t2);
Texture2D<float4> coarse : register(t3);
Texture2D<float4> history : register(t4);
RWTexture2D<float4> dst : register(u0);

float luma(float3 c) { return dot(c,float3(.2126,.7152,.0722)); }
float3 encode(float3 c) {
    c=saturate(c);
    return lerp(12.92*c,1.055*pow(max(c,.000001),1/2.4)-.055,step(.0031308,c));
}

[numthreads(8,8,1)]
void Backdrop(uint3 id:SV_DispatchThreadID) {
    if(id.x>=960 || id.y>=540) return;
    float2 p=id.xy+.5;
    float x=p.x-110*seconds;
    float d=p.y-265-110*sin(x*.006)-38*sin(x*.011+1);
    float3 c=float3(.003,.005,.012)+float3(.04,.12,.23)*exp2(-abs(d)*.025);
    c+=float3(.29,.58,.84)*exp2(-abs(d)*.17);
    c+=float3(.16,.075,.32)*exp2(-abs(d-15)*.09);
    c+=float3(.12,.3,.58)*exp2(-abs(p.y-380-50*cos(x*.009))*.105);
    if(gridMode>.5) {
        float2 q=float2(x,p.y+25*seconds);
        float2 edge=abs(frac(q/40+.5)-.5)*40;
        float lineMask=1-smoothstep(.65,1.65,min(edge.x,edge.y));
        c=lerp(float3(.009,.024,.055),float3(.5,.85,1),lineMask);
        c+=float3(.95,.32,.03)*(1-smoothstep(3,5,abs(frac((q.x+q.y*.4)/200+.5)-.5)*200));
        c+=source[int2(frac(q/float2(240,120))*float2(240,120))].rrr*.85;
    }
    dst[id.xy]=float4(c,1);
}

// Weighted four-corner reduction, with a central box sample.
[numthreads(8,8,1)]
void Reduce(uint3 id:SV_DispatchThreadID) {
    uint w,h; source.GetDimensions(w,h);
    if(id.x>=w/2 || id.y>=h/2) return;
    int2 p=id.xy*2, high=int2(w,h)-1;
    float4 sum=0;
    [unroll] for(int i=0;i<4;i++) {
        int2 a=int2(i&1,i>>1);
        sum+=source[p+a]+source[clamp(p+3*a-1,int2(0,0),high)];
    }
    dst[id.xy]=sum/8;
}

[numthreads(2,1,1)]
void Adapt(uint3 id:SV_DispatchThreadID) {
    float y=0;
    [unroll] for(int j=0;j<4;j++)
    [unroll] for(int i=0;i<8;i++)
        y+=luma(coarse[int2(60+(i-4)*(id.x?9:6), (id.x?48:26)+j*2-3)].rgb)/32;
    float old=history[id.xy].x;
    float next=seconds==0 ? y : lerp(old,y,abs(old-y)>.008?.13:0);
    dst[id.xy]=float4(next,0,0,1);
}

float sd(float2 p,float4 face) {
    return length(float2(max(abs(p.x-face.x)-face.z,0),p.y-face.y))-face.w;
}
float fuse(float a,float b,float k) {
    float h=saturate(.5+.5*(b-a)/k);
    return lerp(b,a,h)-k*h*(1-h);
}
float field(float2 p,bool bar) {
    if(bar) return sd(p,rail);
    return fuse(fuse(sd(p,leftFace),sd(p,centerFace),32),sd(p,rightFace),32);
}
float3 readAt(float2 p) {
    int2 a=clamp(int2(floor(p)),int2(0,0),int2(958,538));
    float2 f=frac(p);
    return lerp(lerp(source[a],source[a+int2(1,0)],f.x),
                lerp(source[a+int2(0,1)],source[a+1],f.x),f.y).rgb;
}
float2 ray(float3 normal,float index,float thickness) {
    float3 t=refract(float3(0,0,-1),normal,1/index);
    return t.xy*thickness/max(.1,-t.z);
}
[numthreads(8,8,1)]
void Composite(uint3 id:SV_DispatchThreadID) {
    if(id.x>=960 || id.y>=540) return;
    float2 p=id.xy;
    float3 bg=source[id.xy].rgb;
    bool bar=p.y>310;
    float d=field(p,bar);
    float3 c=bg*(1-.42*exp2(-abs(field(p-float2(0,8),bar))*.074));
    if(d<1) {
        float2 e=float2(.75,0);
        float2 g=float2(field(p+e,bar)-field(p-e,bar),field(p+e.yx,bar)-field(p-e.yx,bar));
        g*=rsqrt(max(.00001,dot(g,g)));
        float b=bar?22:32;
        float t=saturate(-d/b), slope=1-t;
        float3 n=float3(g*slope,sqrt(max(.0001,1-slope*slope)));
        float thickness=b*(.96+.27*n.z);
        float2 q=p+g*(.15*b*smoothstep(.76,1,slope));
        float3 refr=float3(readAt(q+ray(n,1.45,thickness)).r,
                           readAt(q+ray(n,1.49,thickness)).g,
                           readAt(q+ray(n,1.53,thickness)).b);
        float3 fill=lerp(soft[id.xy/2].rgb,wide[id.xy/4].rgb,.68);
        float brightness=history[int2(bar?1:0,0)].r;
        float3 glass=lerp(fill,refr,.21+.73*slope);
        glass=lerp(luma(glass).xxx,glass,1.22)*lerp(.85,.34,smoothstep(.03,.35,brightness));
        glass+=float3(.023,.029,.045)+coarse[min(id.xy/8,uint2(119,66))].rgb*.09;
        float facing=dot(g,normalize(float2(-.55+hover*.9,-1)));
        float rim=.04+.96*pow(1-n.z,5);
        glass+=(rim+.43*exp2(min(0,d)*.93))*(.23+.77*abs(facing));
        glass+=pow(saturate(dot(n,normalize(float3(-.4+.8*hover,-.6,.67)))),20)*.22;
        glass+=float3(.13,.21,.31)*hover*exp2(-length(p-leftFace.xy)*.023);
        c=lerp(c,glass,saturate(.5-d));
    }
    if(bar) {
        float2 center=float2(slider,rail.y);
        float2 v=p-center;
        float r=length(v)/29;
        if(r<1) {
            float3 lens=readAt(center+v*(.65+.15*r*r));
            c=lerp(c,lens,.62)+.085+.48*pow(r,14)+.33*exp2(-length(v+float2(9,17))*.18);
        }
    }
    // Offscreen composite is opaque; no transparent WPF host in phase one.
    dst[id.xy]=float4(encode(c),1);
}
