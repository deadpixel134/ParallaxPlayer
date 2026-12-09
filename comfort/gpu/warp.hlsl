// All disparities in this pass are signed pixels on a 480-wide rectified eye.
// Positive means left feature x minus right feature x. No camera-FOV conversion.
#define W 480
#define H 240
#define NX 80
#define NY 60
#define TILE int2(W/NX,H/NY)
cbuffer Frame : register(b0) {
    uint packing, swapped, fresh, flags;
    float dt, invWidth, invHeight, padding;
    float2 focusUV, reserved;
};

#if defined(PREP)
Texture2D<float4> movie : register(t0);
SamplerState linearClamp : register(s0);
RWTexture2D<float2> thumb : register(u0);
float2 eyes(float2 uv) {
    float2 scale=packing==1 ? float2(.5,1) : float2(1,.5);
    uv=clamp(uv,.5*float2(invWidth,invHeight)/scale,1-.5*float2(invWidth,invHeight)/scale);
    float3 w=float3(.2126,.7152,.0722);
    float2 luma=float2(dot(movie.SampleLevel(linearClamp,uv*scale,0).rgb,w),
                       dot(movie.SampleLevel(linearClamp,uv*scale+1-scale,0).rgb,w));
    return swapped ? luma.yx : luma;
}
[numthreads(8,8,1)]
void Prepare(uint2 p:SV_DispatchThreadID) {
    float2 uv=(p+.5)/float2(W,H), delta=.28/float2(W,H);
    thumb[p]=.25*(eyes(uv-delta)+eyes(uv+delta)+eyes(uv+float2(delta.x,-delta.y))+
                  eyes(uv+float2(-delta.x,delta.y)));
}
#endif

#if defined(MATCH)
Texture2D<float2> thumb : register(t0);
RWTexture2D<float4> matches : register(u0);
groupshared float2 pixels[69*7];
groupshared float2 costs[64];
groupshared float2 textureSigma;
// 63 shifts in parallel, sharing the entire two-eye search window.
[numthreads(64,1,1)]
void Match(uint lane:SV_GroupIndex,uint2 tile:SV_GroupID) {
    int2 center=int2(tile)*TILE+TILE/2;
    for(uint i=lane;i<69*7;i+=64) {
        int2 pos=clamp(center+int2(int(i%69)-34,int(i/69)-3),0,int2(W-1,H-1));
        pixels[i]=thumb.Load(int3(pos,0))*255;
    }
    GroupMemoryBarrierWithGroupSync();
    int d=int(lane)-31;
    float2 sad=0,bias=0,mean=0,squares=0;
    if(lane<63) {
        [unroll] for(int y=0;y<7;y++) {
            [unroll] for(int x=-3;x<=3;x++) {
                uint k=y*69+34+x;
                float2 a=pixels[k];
                float2 delta=a-float2(pixels[int(k)-d].y,pixels[int(k)+d].x);
                sad+=abs(delta);
                bias+=delta;
                if(lane==31) { mean+=a; squares+=a*a; }
            }
        }
    }
    costs[lane]=lane<63?(sad-.65*abs(bias))/49:1e6;
    if(lane==31) textureSigma=sqrt(max(0,squares/49-mean*mean/(49*49)));
    GroupMemoryBarrierWithGroupSync();
    if(lane==0) {
        float4 outp=0;
        // A narrow zero-disparity feature can occupy only part of a matching
        // patch. Protect coherent runs of equal luminance in the two source eyes.
        bool coincident=false;
        for(int yy=1;yy<6;yy++) {
            uint run=0;
            for(int xx=-3;xx<=3;xx++) {
                float2 c=pixels[yy*69+34+xx];
                run=abs(c.x-c.y)<.85?run+1:0;
                if(run>=4)coincident=true;
            }
        }
        [unroll] for(int eye=0;eye<2;eye++) {
            int k=0;
            [loop] for(int j=1;j<63;j++) if(costs[j][eye]<costs[k][eye]) k=j;
            float second=1e6;
            [loop] for(int other=0;other<63;other++) if(abs(other-k)>1) second=min(second,costs[other][eye]);
            float raw=costs[k][eye],gap=(second-raw)/max(1,second);
            float qa=costs[max(0,k-1)][eye],qc=costs[min(62,k+1)][eye];
            float delta=raw<.001?0:clamp(.5*(qa-qc)/max(.01,qa+qc-2*raw),-.5,.5);
            float quality=textureSigma[eye]>=3 && k>0 && k<62 &&
                gap>.18 && raw<.68*textureSigma[eye]+1.5 ? saturate(gap*2) : 0;
            if(quality>0 && raw>1) {
                float vertical=1e5;
                [unroll] for(int direction=-1;direction<=1;direction+=2) {
                    float aligned=0;
                    [unroll] for(int y=-2;y<=2;y++) [unroll] for(int x=-2;x<=2;x++) {
                        int2 pos=clamp(center+int2(x,y),0,int2(W-1,H-1));
                        int2 rp=clamp(pos+int2((eye?1:-1)*(k-31),direction),0,int2(W-1,H-1));
                        aligned+=abs(thumb.Load(int3(pos,0))[eye]-thumb.Load(int3(rp,0))[1-eye])*255;
                    }
                    vertical=min(vertical,aligned/25);
                }
                if(vertical+1<raw*.6)quality=0;
            }
            outp[eye]=k-31+delta;
            // Exact local agreement, including a flat interior, protects authored overlays.
            bool zeroSurface=costs[31][eye]<1.5 || (coincident && costs[31][eye]<raw+1.5);
            outp[eye+2]=zeroSurface ? (textureSigma[eye]>=4 && costs[31][eye]<1.5 ? -2 : -1) : quality;
        }
        matches[tile]=outp;
    }
}
#endif

#if defined(GLOBAL)
Texture2D<float4> matches : register(t0);
Texture2D<float2> current : register(t1);
Texture2D<float2> previous : register(t2);
Texture2D<float4> oldState : register(t3);
RWTexture2D<float4> state : register(u0);
groupshared uint focusVotes[64];
groupshared uint central[32], farBins[32], zones[4], nearCount, farCount;
groupshared uint oldSum[2],newSum[2],oldSq[2],newSq[2],product[2],changed[2];
[numthreads(64,1,1)]
void Global(uint lane:SV_GroupIndex) {
    focusVotes[lane]=0;
    if(lane<32) { central[lane]=0;farBins[lane]=0; }
    if(lane<4) zones[lane]=0;
    if(!lane) nearCount=farCount=0;
    if(lane<2) oldSum[lane]=newSum[lane]=oldSq[lane]=newSq[lane]=product[lane]=changed[lane]=0;
    GroupMemoryBarrierWithGroupSync();
    for(uint i=lane;i<NX*NY;i+=64) {
        uint2 p=uint2(i%NX,i/NX);
        float2 rel=(float2(p)+.5)/float2(NX,NY)-.5;
        float4 m=matches.Load(int3(p,0));
        // Match.x describes a feature in the left eye. Locate it in the binocular midpoint view.
        float2 relativeToFocus=(flags&8) ? rel+.5-float2(m.x/(2*W),0)-focusUV : rel;
        if(flags&16) {
            // Votes are in binocular midpoint coordinates. A flat blank region
            // supplies no depth; a textured, coincident feature votes for zero.
            float d=m.z==-2 ? 0 : m.x;
            float2 delta=(float2(p)+.5)/float2(NX,NY)-float2(.5*d/W,0)-focusUV;
            float radius=length(delta/float2(.095,.115));
            if(radius<1 && (m.z>.30 || m.z==-2)) {
                int rx=int(round(p.x-d/TILE.x));
                float4 reverse=matches.Load(int3(clamp(rx,0,NX-1),p.y,0));
                bool consistent=m.z==-2 ? reverse.w==-2 :
                    reverse.w>.30 && abs(reverse.y-d)<2.;
                if(rx>=0 && rx<NX && consistent)
                    InterlockedAdd(focusVotes[clamp(int(round(d))+31,0,62)],radius<.5?3:1);
            }
        }
        if(!(flags&16)) {
            bool inner=abs(relativeToFocus.x)<.052 && abs(relativeToFocus.y)<.055;
            if(inner && (flags&8) && m.z>.35) {
                int rightX=int(round(float(p.x)-m.x/TILE.x));
                float4 other=matches.Load(int3(clamp(rightX,0,NX-1),p.y,0));
                inner=rightX>=0 && rightX<NX && other.w>.35 && abs(other.y-m.x)<1.5;
            }
            if(inner && m.z>.35 && m.x>1.1) {
                InterlockedAdd(central[clamp(int(round(m.x)),0,31)],1);
                InterlockedAdd(nearCount,1);
            }
            bool outer=abs(rel.x)>.24 || abs(rel.y)>.3;
            if(outer && (m.z>.50 || m.z<0)) {
                uint bin=m.z<0?0:clamp(int(floor(m.x*2)),0,31);
                InterlockedAdd(farBins[bin],1);
                InterlockedAdd(farCount,1);
                uint zone=abs(rel.x)>abs(rel.y)?(rel.x>0?1:0):(rel.y>0?3:2);
                InterlockedAdd(zones[zone],1);
            }
        }
        int2 at=int2(p)*TILE+TILE/2;
        uint2 a=round(previous.Load(int3(at,0))*255), b=round(current.Load(int3(at,0))*255);
        [unroll] for(uint eye=0;eye<2;eye++) {
            InterlockedAdd(oldSum[eye],a[eye]);InterlockedAdd(newSum[eye],b[eye]);
            InterlockedAdd(oldSq[eye],a[eye]*a[eye]);InterlockedAdd(newSq[eye],b[eye]*b[eye]);
            InterlockedAdd(product[eye],a[eye]*b[eye]);
            if(abs(int(a[eye])-int(b[eye]))>8) InterlockedAdd(changed[eye],1);
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if(!lane) {
        float n=NX*NY;
        bool cut=false;
        [unroll] for(uint eye=0;eye<2;eye++) {
            float covariance=product[eye]-oldSum[eye]*(float(newSum[eye])/n);
            float norm=sqrt(max(0,oldSq[eye]-oldSum[eye]*(float(oldSum[eye])/n))*
                            max(0,newSq[eye]-newSum[eye]*(float(newSum[eye])/n)));
            cut=cut || (!fresh && float(changed[eye])>n*.25 &&
                (covariance<.50*norm || abs(float(oldSum[eye])-float(newSum[eye]))>20*n));
        }
        if(flags&16) {
            uint total=0, peak=0, mode=31;
            [loop] for(uint bin=0;bin<63;bin++) {
                total+=focusVotes[bin];
                uint support=focusVotes[bin]*2;
                if(bin>0)support+=focusVotes[bin-1];
                if(bin<62)support+=focusVotes[bin+1];
                if(support>peak){peak=support;mode=bin;}
            }
            uint count=0; float sum=0;
            for(int index=max(0,int(mode)-2);index<=min(62,int(mode)+2);index++) {
                count+=focusVotes[index]; sum+=(float(index)-31.)*float(focusVotes[index]);
            }
            bool confident=count>=6u && float(count)>=float(total)*.38f;
            float disparity=confident ? sum/float(max(1u,count)) : 0;
            state[uint2(0,0)]=float4(disparity,disparity,float(count)/float(max(1u,total)),cut?2.0f:(confident?1.0f:0.0f));
            return;
        }
        uint best=0,votes=0;
        for(uint d=1;d<31;d++) {
            uint v=central[d-1]+2*central[d]+central[d+1];
            if(v>votes) {best=d;votes=v;}
        }
        uint count=0,k=0;
        [loop] for(k=0;k<31;k++) {count+=farBins[k];if(count>=max(1u,farCount/20))break;}
        uint rival=0;
        for(uint other=1;other<31;other++)
            if(abs(int(other)-int(best))>2)rival=max(rival,central[other-1]+2*central[other]+central[other+1]);
        float confidence=saturate((float(votes)-.6*rival)/max(1.,2.*nearCount));
        float4 prior=oldState.Load(int3(0,0,0));
        bool tracking=!fresh && (prior.w==1 || prior.w==3);
        bool farVerified=min(min(zones[0],zones[1]),min(zones[2],zones[3]))>=30u;
        bool supported=nearCount>=(tracking?4u:5u) &&
                       float(votes)>=nearCount*(tracking?.77:.85);
        // Every new image must establish its own far bound. Relax a bound gradually.
        float limit=farVerified?max(0,k*.5-.65):0;
        // With an inconclusive/infinite background, operate only inside a locally
        // verified foreground surface. Field() checks both eyes around every tile.
        bool localOnly=(flags&8) && limit<=0 && supported && best>=3 && confidence>=.48;
        if(localOnly) limit=min(3.,.35*(best-1.));
        if(!fresh && !cut) limit=min(limit,prior.z+48*dt);
        // The CPU budget has already admitted this physical write. Paused A/B uses its
        // current verified geometry even when an earlier sample requested playback release.
        bool playbackRelease=(flags&4) && !(flags&2);
        // With head steering, looking at a depth consistent with the far layer needs no near relief.
        float excess=(flags&8) ? max(0,float(best)-(farVerified?k*.5:0.)-1.) : float(best);
        float goal=(farVerified || localOnly) && supported && !playbackRelease ? min(.84*excess*smoothstep(.28,.66,confidence),1.5*(W/NX)) : 0;
        float last=fresh?0:prior.x;
        // Explicit paused A/B can immediately adopt this frame's verified goal.
        float applied=(flags&2)?goal:clamp(goal,last-min(1.1,72*dt),last+min(.75,42*dt));
        // A vanished central match cannot authorize displacement of the remaining background.
        applied=cut || !nearCount || (fresh && !(flags&2)) ? 0 : min(applied,limit);
        // A single safe image between two far-bound vetoes must not flash a correction.
        // Retain this image's independently measured limit for confirmation on the next write.
        if(!fresh && !(flags&2) && prior.z<=0) applied=0;
        state[uint2(0,0)]=float4(applied,min(goal,limit),limit,cut?2:(goal>0?(localOnly?3:1):0));
    }
}
#endif

#if defined(FIELD)
Texture2D<float4> matches : register(t0);
Texture2D<float4> state : register(t1);
Texture2D<float4> priorField : register(t2);
RWTexture2D<float4> field : register(u0);
[numthreads(8,8,1)]
void Field(uint2 p:SV_DispatchThreadID) {
    if(p.x>=NX||p.y>=NY)return;
    float4 decision=state.Load(int3(0,0,0));
    float shift=decision.x;
    float gain=1, valid=0, possible=0;
    for(int j=-2;j<=2;j++) for(int i=-2;i<=2;i++) {
        int2 xy=clamp(int2(p)+int2(i,j),0,int2(NX-1,NY-1));
        float4 m=matches.Load(int3(xy,0));
        float dist=max(abs(i),abs(j));
        if(decision.w==3 && dist<=1) {
            // For local-only relief, require consistent forward/reverse matches
            // at the mapped coordinate. Erode the mask near occlusion boundaries.
            int rx=int(round(xy.x-m.x/TILE.x));
            float4 right=matches.Load(int3(clamp(rx,0,NX-1),xy.y,0));
            if(rx<0 || rx>=NX || m.z<=.45 || right.w<=.45 ||
               min(m.x,right.y)<shift+1. || abs(m.x-right.y)>1.5) gain=0;
        }
        if(m.z<0 || m.w<0)gain=0;
        else if((m.z>.40 && m.x<shift+.45) || (m.w>.40 && m.y<shift+.45))
            gain=min(gain,dist<=1 ? 0 : .5);
        if(dist<=1) {
            possible++;
            valid+=(m.z>.4 && m.x>=shift+.45 || m.w>.4 && m.y>=shift+.45)?1:0;
        }
    }
    gain*=smoothstep(.2,.65,valid/possible);
    if(flags&8) {
        // Taper in angular distance; longitude spans fewer degrees near the poles.
        float2 uv=(float2(p)+.5)/float2(NX,NY);
        float2 delta=uv-focusUV;
        delta.x*=cos((uv.y-.5)*3.14159265);
        gain*=1-smoothstep(.09,.20,length(delta));
    }
    float current=gain*shift;
    // History can only lower an independently verified current-image displacement.
    if(!fresh && !(flags&2))
        current=min(current,priorField.Load(int3(p,0)).r*(W*.06)+min(.75,42*dt));
    field[p]=float4(saturate(current/(W*.06)),0,0,1);
}
#endif

#if defined(OBSERVE)
Texture2D<float4> field : register(t0);
RWTexture2D<float4> output : register(u0);
groupshared uint peak,nonzero;
[numthreads(64,1,1)]
void Observe(uint lane:SV_GroupIndex) {
    if(!lane){peak=nonzero=0;}
    GroupMemoryBarrierWithGroupSync();
    for(uint i=lane;i<NX*NY;i+=64) {
        uint value=round(field.Load(int3(i%NX,i/NX,0)).r*255);
        InterlockedMax(peak,value);
        if(value)InterlockedAdd(nonzero,1);
    }
    GroupMemoryBarrierWithGroupSync();
    if(!lane) {
        float center=0;
        int2 origin=clamp(int2(focusUV*float2(NX,NY)),int2(1,1),int2(NX-1,NY-1));
        for(int y=-1;y<=0;y++)for(int x=-1;x<=0;x++)center+=field.Load(int3(origin+int2(x,y),0)).r*.25;
        output[uint2(0,0)]=float4(center*W*.06,peak*(W*.06/255),nonzero/(float)(NX*NY),0);
    }
}
#endif
