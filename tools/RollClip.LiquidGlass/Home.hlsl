cbuffer Frame : register(b0) {
    uint2 resolution;
    uint shapeCount, groupCount;
    float seconds, resetHistory, scale, corner;
    float4 flow; // pointer xy and local travel zw (physical px)
    float4 lens; // centre xy and half size zw, zero when absent
}
struct GlassShape {
    float4 rect; // top left and size in physical pixels
    float4 clipRect; // left, top, right, bottom
    float4 motion; // hover, squish, state, fuse radius
    float radius;
    uint kind, groupId, layerId;
    uint profile;
    float3 padding;
};
StructuredBuffer<GlassShape> shapes:register(t5);
StructuredBuffer<float4> bounds:register(t6);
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
    if(any(id.xy>=resolution)) return;
    float2 p=(id.xy+.5)*float2(960,540)/resolution;
    float x=p.x-110*seconds;
    float d=p.y-265-110*sin(x*.006)-38*sin(x*.011+1);
    float3 c=float3(.003,.005,.012)+float3(.04,.12,.23)*exp2(-abs(d)*.025);
    c+=float3(.29,.58,.84)*exp2(-abs(d)*.17);
    c+=float3(.16,.075,.32)*exp2(-abs(d-15)*.09);
    c+=float3(.12,.3,.58)*exp2(-abs(p.y-380-50*cos(x*.009))*.105);
    // Keep the wave visible without washing out white captions.
    dst[id.xy]=float4(c*.46/(1+1.9*luma(c)),1);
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


[numthreads(8,1,1)]
void Adapt(uint3 id:SV_DispatchThreadID) {
    if(id.x>=groupCount) return;
    float4 box=bounds[id.x];
    float y=0;
    [unroll] for(int i=0;i<16;++i) {
        float2 p=lerp(box.xy,box.zw,(float2(i%4,i/4)+.5)/4);
        y+=luma(coarse[int2(clamp(p/8,0,float2(resolution/8-1)))].rgb)/16;
    }
    float old=history[id.xy].x;
    float next=resetHistory>0 ? y : lerp(old,y,abs(old-y)>.008?.13:0);
    dst[id.xy]=float4(next,0,0,1);
}
float rounded(float2 p,float4 box,float radius) {
    float2 q=abs(p-box.xy-box.zw*.5)-box.zw*.5+radius;
    return length(max(q,0))+min(max(q.x,q.y),0)-radius;
}
// Return signed distance and its analytical gradient together. The derivative
// of a polynomial smooth minimum is the same interpolation of both gradients.
float3 distanceGradient(float2 p, GlassShape f) {
    float2 halfSize=max(f.rect.zw*.5,.001);
    float2 delta=p-f.rect.xy-halfSize;
    if(f.kind==1) {
        float2 uv=delta/halfSize;
        float r=length(uv), b=min(halfSize.x,halfSize.y);
        return float3((r-1)*b,uv*b/(max(.0001,r)*halfSize));
    }
    float radius=min(f.radius,min(halfSize.x,halfSize.y));
    float2 q=abs(delta)-halfSize+radius;
    float2 outside=max(q,0);
    float len=length(outside);
    float2 axis=q.x>q.y ? float2(1,0) : float2(0,1);
    return float3(len+min(max(q.x,q.y),0)-radius,sign(delta)*(len>.0001?outside/max(.0001,len):axis));
}
float3 readAt(float2 p) {
    int2 a=clamp(int2(floor(p)),int2(0,0),int2(resolution)-2);
    float2 f=saturate(p-a);
    return lerp(lerp(source[a],source[a+int2(1,0)],f.x),
                lerp(source[a+int2(0,1)],source[a+1],f.x),f.y).rgb;
}
// Adapted from liquidGL v3 (NaughtyDuk, MIT; see licenses/liquidGL.txt).
// A narrow, high-power bevel rides on a much gentler shoulder.
// Measure displacement in physical pixels so resizing cannot change lens power.
float bend(float edge) {
    float e2=edge*edge, e4=e2*e2;
    return .31*edge+1.04*e4*e4*e2;
}
float3 disperse(float2 p,float2 offset) {
    return float3(readAt(p+offset*.975).r,readAt(p+offset).g,readAt(p+offset*1.025).b);
}

groupshared uint hit[256];
groupshared uint indices[256];
groupshared uint count;
[numthreads(16,16,1)]
void Composite(uint3 id:SV_DispatchThreadID,uint3 tile:SV_GroupID,uint lane:SV_GroupIndex) {
    if(lane<shapeCount) {
        GlassShape item=shapes[lane];
        float2 origin=tile.xy*16;
        float pad=44*scale+item.motion.w*.25;
        hit[lane]=all(item.rect.xy-pad<origin+16)&&all(item.rect.xy+item.rect.zw+pad>origin);
    }
    GroupMemoryBarrierWithGroupSync();
    // Preserve layer and group order; no atomic append ordering dependency.
    if(lane==0) {
        count=0;
        for(uint j=0;j<shapeCount;j++) if(hit[j]) indices[count++]=j;
    }
    GroupMemoryBarrierWithGroupSync();
    if(any(id.xy>=resolution)) return;
    float2 p=id.xy+.5;
    float3 c=source[id.xy].rgb;
    float reach=1-smoothstep(0,64*scale,length(p-flow.xy));
    float2 warped=p-flow.zw*reach;
    [loop] for(uint i=0;i<count;) {
        GlassShape shape=shapes[indices[i++]];
        float3 field=distanceGradient(warped,shape);
        [loop] while(i<count) {
            GlassShape other=shapes[indices[i]];
            if(other.groupId!=shape.groupId) break;
            float3 next=distanceGradient(warped,other);
            float k=max(.001,other.motion.w);
            float h=saturate(.5+.5*(next.x-field.x)/k);
            field=lerp(next,field,h);
            field.x-=k*h*(1-h);
            i++;
        }
        float d=field.x;
        float2 g=field.yz;
        float mask=all(p>=shape.clipRect.xy)&&all(p<shape.clipRect.zw);
        float shadow=max(0,d-7*scale*g.y);
        float3 under=c*(1-mask*.39*exp2(-shadow*shadow/(165*scale*scale)));
        if(d>=1) { c=under; continue; }
        float confidence=smoothstep(.18,.91,length(g));
        g*=rsqrt(max(.00001,dot(g,g)));
        float b=max(1,min(shape.radius*.84,14*scale));
        float t=saturate(-d/b);
        float slope=(1-smoothstep(0,1,t))*lerp(1,confidence,smoothstep(0,3,-d));
        float3 n=float3(g*slope,sqrt(max(.0001,1-slope*slope)));
        float2 offset=g*(b*bend(slope))+(p-warped)*.55;
        float3 refr=disperse(p-.5,offset);
        float3 fill=lerp(soft[min(id.xy/2,resolution/2-1)].rgb,wide[min(id.xy/4,resolution/4-1)].rgb,.68);
        float brightness=history[int2(shape.groupId,0)].r;
        float3 glass=lerp(fill,refr,.76+.22*slope);
        glass=max(0,lerp(luma(glass).xxx,glass,1.31))*lerp(.91,.34,smoothstep(.03,.35,brightness));
        float3 ambient=coarse[min(id.xy/8,resolution/8-1)].rgb;
        glass+=float3(.002,.003,.005)+ambient*.095;
        float2 lightDir=normalize(float2(-1+.32*shape.motion.x,-1)+.08*reach*flow.zw/scale);
        float facing=dot(g,lightDir);
        float key=pow(saturate(facing),7);
        float bounce=pow(saturate(-facing),9);
        float3 edge=lerp(ambient,readAt(p+g*4),.52);
        float peak=max(max(edge.r,edge.g),edge.b);
        float3 chroma=saturate(lerp(luma(edge).xxx,edge,1.4)/max(.001,peak));
        float3 lightColor=lerp(float3(1,1,1),chroma,.63*smoothstep(.012,.18,peak));
        float rim=.04+.96*pow(1-n.z,5);
        float wall=exp2(min(0,d)*1.28);
        glass+=lightColor*.105*key*exp2(-abs(d+.72)*3.1);
        glass*=1-.33*wall;
        glass+=lightColor*(.02+1.12*key+.69*bounce)*(rim*slope+.81*wall);
        glass+=edge*.28*slope;
        float3 specDir=normalize(float3(lightDir,.76));
        glass+=lightColor*pow(saturate(dot(n,specDir)),28)*.17*confidence;

        // Dual glints follow interaction, with no clock-driven idle redraw.
        float2 uv=(p-shape.rect.xy)/shape.rect.zw;
        float2 shift=reach*flow.zw/(scale*42);
        float keyGlow=1-smoothstep(0,.42,length(uv-float2(.24,.04)-shift));
        float returnGlow=1-smoothstep(0,.38,length(uv-float2(.78,.98)+shift));
        glass+=(.012+.016*reach*saturate(length(flow.zw)/scale))*(keyGlow+.65*returnGlow);
        c=lerp(under,glass,mask*saturate(.5-d));
    }
    dst[id.xy]=float4(c,1);
}
// Render-target conversion to B8G8R8A8_UNORM without requiring BGRA UAV support.
float4 VS(uint vid:SV_VertexID):SV_Position {
    return float4(vid==1?3:-1,vid==2?-3:1,0,1);
}
// Use the existing format conversion pass to refract the finished lower
// glass layer. WPF labels stay sharp, outside the GPU backdrop.
float4 PS(float4 pos:SV_Position):SV_Target {
    float2 p=pos.xy;
    float3 c=source[int2(p)].rgb;
    float2 v=p-lens.xy;
    [branch] if(lens.w>0 && all(abs(v)<lens.zw+8*scale)) {
        float2 q=abs(v)-float2(lens.z-lens.w,0);
        float2 radial=max(q,0)*sign(v);
        float len=length(radial);
        float d=len-lens.w;
        float2 g=radial/max(len,.0001);
        c*=1-.46*exp2(-pow(max(0,d-2*scale*g.y)/scale,2)*.17);
        if(d<.5) {
            float e=1-smoothstep(0,8*scale,-d);
            float2 offset=g*(8*scale*bend(e));
            float3 clear=disperse(lens.xy-.5+v*.74,offset);
            float facing=dot(g,normalize(float2(-.62,-1)));
            float stripe=exp2(-abs(d/scale+.92)*2.45);
            float shine=pow(saturate(facing),6)+.55*pow(saturate(-facing),8);
            float2 spot=v/lens.zw+float2(.48,.69);
            clear=clear*1.21+float3(.005,.009,.014);
            clear+=(.062+.86*shine)*stripe+.38*exp2(-dot(spot,spot)*47);
            c=lerp(c,clear,saturate(.5-d));
        }
    }
    float alpha=saturate(.5-rounded(p,float4(0,0,resolution),corner));
    return float4(encode(c)*alpha,alpha);
}
