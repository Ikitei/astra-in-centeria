"""Build original humanoid clips in VRM 1.0 coordinates (+Z forward)."""
from math import sin, cos, pi, radians, ceil
import hashlib, json, struct, sys
from zipfile import ZipFile, ZipInfo
from pathlib import Path

bones = {}
def bone(name, parent, *offset):
    bones[name] = (parent, offset)

bone("hips", None, 0, .94, 0)
bone("spine","hips",0,.11,0)
bone("chest","spine",0,.19,0)
bone("neck","chest",0,.23,0)
bone("head","neck",0,.09,0)
sides = [("left",1),("right",-1)]
for side,s in sides:
    bone(side+"UpperArm","chest",s*.18,.17,0)
    bone(side+"LowerArm",side+"UpperArm",s*.28,0,0)
    bone(side+"Hand",side+"LowerArm",s*.24,0,0)
    bone(side+"UpperLeg","hips",s*.092,0,0)
    bone(side+"LowerLeg",side+"UpperLeg",0,-.43,0)
    bone(side+"Foot",side+"LowerLeg",0,-.43,0)

def rotation(x=0,y=0,z=0):
    # X * Y * Z: lower the arm from T, then swing it forward.
    a,b,c = [radians(v)/2 for v in (x,y,z)]
    i,j,k = sin(a),sin(b),sin(c)
    l,m,n = cos(a),cos(b),cos(c)
    return [i*m*n+l*j*k,l*j*n-i*m*k,l*m*k+i*j*n,l*m*n-i*j*k]

def mul(a,b):
    x,y,z,w=a
    i,j,k,l=b
    return [w*i+x*l+y*k-z*j,w*j-x*k+y*l+z*i,w*k+x*j-y*i+z*l,w*l-x*i-y*j-z*k]

def shot(t):
    # Seconds, torso yaw, forward tilt, firing arm elevation, elbow, off arm, knee.
    keys=[(0,0,5,16,42,15,12),(.08,-32,-6,-32,105,48,31),
          (.13,23,17,90,2,-32,19),(.16,24,16,90,2,-35,18),
          (.215,12,1,106,23,-19,23),(.30,5,6,61,45,-4,16),(.46,0,5,16,42,15,12)]
    for a,b in zip(keys,keys[1:]):
        if t<=b[0]:
            u=(t-a[0])/(b[0]-a[0])
            u=u*u*(3-2*u)
            return [v+(w-v)*u for v,w in zip(a[1:],b[1:])]

def smooth(a,b,t):
    u=max(0,min(1,(t-a)/(b-a)))
    return u*u*(3-2*u)

def delivery(p,action,t):
    # One arm cradles the load. The free hand trails the opposite knee.
    lift=smooth(.40,.90,t) if action=="pickup" else 1
    if action=="offer": lift=1-smooth(.42,.92,t)
    reach=smooth(.03,.44,t)*(1-smooth(.46,.92,t)) if action=="pickup" else 0
    present=smooth(.04,.41,t)*(1-smooth(.55,.96,t)) if action=="offer" else 0
    # Hips turn toward the leading knee, shoulders counter-rotate.
    pitch=4+34*reach+9*present
    yaw=5*lift+12*reach+13*present
    p["hips"]=rotation(0,0,0)
    p["spine"]=rotation(pitch*.58,yaw*.5,-3*lift)
    p["chest"]=rotation(pitch*.42,yaw*.5,2*lift+5*reach)
    p["neck"]=rotation(-pitch*.38,-yaw*.55,-2*reach)
    p["head"]=rotation(-pitch*.45+14*reach+4*present+2*lift,-yaw*.45,2*lift)
    # Draw the right elbow back as the palm comes up and in. Unfold on hand-off.
    angle=4+4*lift+34*reach+60*present
    fold=14+91*lift*(1-present)+12*present
    p["rightUpperArm"]=mul(rotation(0,31*lift*(1-present)-6*present),rotation(-angle,0,81+5*lift))
    p["rightLowerArm"]=rotation(0,fold)
    p["rightHand"]=rotation(-8*lift,-9*lift+5*present,6+5*lift)
    p["leftUpperArm"]=rotation(3+16*reach+11*present,0,-76+12*reach)
    p["leftLowerArm"]=rotation(0,-18-10*reach)
    p["leftHand"]=rotation(0,5,6)
    for side,sign in sides:
        knee=9+58*reach+9*present
        thigh=-.52*knee-6*reach+sign*(9*reach+6*present)
        p[side+"UpperLeg"]=rotation(thigh,0,sign*(3+4*reach))
        p[side+"LowerLeg"]=rotation(knee)
        p[side+"Foot"]=rotation(-thigh-knee)
    p["root"]=[-.012*lift,.928-.145*reach-.012*present,.038*present-.035*reach]

# Heel contact, load, support, push-off and recovery. Each key gives
# cycle fraction, thigh pitch, knee flexion, foot pitch in world space.
walk_keys=[(0,-23,8,-11),(.105,-21,19,0),(.27,-4,9,0),(.43,13,10,4),
           (.55,16,29,28),(.66,1,56,41),(.79,-25,52,14),(.91,-30,26,-3),(1,-23,8,-11)]
run_keys=[(0,-31,18,-4),(.12,-26,38,0),(.28,7,22,4),(.40,23,36,34),
          (.56,12,81,56),(.71,-24,87,31),(.85,-45,57,6),(1,-31,18,-4)]
turn_keys=[(0,0,10,0),(.25,-5,12,0),(.47,-8,16,3),(.68,-22,41,9),
           (.84,-16,23,1),(1,0,10,0)]

def sample(keys,u):
    # Cyclic cubic interpolation, with velocities scaled to unequal key spacing.
    for i,(a,b) in enumerate(zip(keys,keys[1:])):
        if u<=b[0]:
            prev=keys[i-1] if i else keys[-2]
            nxt=keys[i+2] if i+2<len(keys) else keys[1]
            dt=b[0]-a[0]
            x=(u-a[0])/dt
            h=x*x*(3-2*x)
            return [a[k]+(b[k]-a[k])*h+
                x*(1-x)**2*dt*(b[k]-prev[k])/(b[0]-prev[0]+(i==0))-
                x*x*(1-x)*dt*(nxt[k]-a[k])/(nxt[0]-a[0]+(i+2==len(keys)))
                for k in (1,2,3)]

small_steps={"tiny":.24,"short":.58,"tiny_loaded":.24,"short_loaded":.58,"hold":0}

def locomotion(action,t):
    running=action in ("run","hurry")
    loaded=action in ("carry","hurry","hold") or action.endswith("_loaded")
    scale=small_steps.get(action,1)
    turn=action in ("turn","turn_loaded")
    keys=turn_keys if turn else run_keys if running else walk_keys
    phase=2*pi*t
    weight=scale*sin(phase+.15)
    swing=scale*cos(phase-.23)
    delay=scale*cos(phase-.53)
    force=.38 if turn else 1.23 if running else 1
    roll=weight*(2.2 if running else 3.2)
    lean=5+8*running+1.6*scale*sin(2*phase-.7)
    brace=5 if loaded else 0
    p={"hips":rotation(0,-5*force*scale*cos(phase),roll),
       "spine":rotation(.55*lean,force*5*swing+.5*brace,-1.32*roll-.45*brace),
       "chest":rotation(.45*lean,force*6*delay+.5*brace,.32*brace),
       "neck":rotation(-.45*lean,-.55*brace,-.4*weight),
       "head":rotation(-.37*lean+.65*scale*sin(2*phase-.91),-4*force*delay-.45*brace,.65*weight)}
    support=0
    for side,sign in sides:
        u=(t+(0 if sign==1 else .5))%1
        thigh,knee,toe=sample(keys,u)
        # Shorten the reach around a relaxed bent-knee stance. Keep toe clearance.
        thigh=-4+scale*(thigh+4)
        knee=8+scale*(knee-8)
        toe*=scale
        support=max(support,.43*(cos(radians(thigh))+cos(radians(thigh+knee))))
        p[side+"UpperLeg"]=rotation(thigh,-sign*3,sign*3-roll*.85)
        p[side+"LowerLeg"]=rotation(knee)
        p[side+"Foot"]=rotation(toe-thigh-knee,0,-sign*2)
        # At heel strike the same-side hand trails behind the hip.
        pitch=sign*(16+10*running)*force*swing+3+7*running
        elbow=21+37*running-sign*(8+7*running)*delay
        p[side+"UpperArm"]=rotation(pitch,0,-sign*(80-3*running+2*weight))
        p[side+"LowerArm"]=rotation(0,-sign*elbow)
        p[side+"Hand"]=rotation(2*weight,sign*(5+4*scale*cos(phase-.84)),sign*5)
    if loaded:
        p["rightUpperArm"]=mul(rotation(0,31),rotation(-8+3*swing+2*scale*sin(2*phase),0,86))
        p["rightLowerArm"]=rotation(0,105+4*delay-2*scale*sin(2*phase))
        p["rightHand"]=rotation(-8,-9,11+2*weight)
    height=.08+support if not running else .883-.037*sin(2*phase)
    p["root"]=[(.022 if running else .038)*weight-.012*loaded,height,.009*scale*sin(2*phase-.42)]
    return p

def pose(action,t):
    phase=2*pi*t
    def pulse(start,peak,end):
        if t<=start or t>=end: return 0
        u=(t-start)/(peak-start) if t<peak else (end-t)/(end-peak)
        return u*u*(3-2*u)
    if action in small_steps or action in ("walk","run","carry","hurry","turn","turn_loaded"):
        return locomotion(action,t)
    if action in ("pickup","offer"):
        p={}
        delivery(p,action,t)
        return p
    moving=action in ("walk","run")
    fast=action=="run"
    sway=sin(phase) if moving else 0
    breath=0 if moving else sin(phase)
    cheer=pulse(0,.35,1) if action=="victory" else 0
    guard=1 if action=="guard" else 0
    lean=4+9*fast+4*guard
    twist=6*sway+5*guard
    p={"hips":rotation(0,-4*sway,2*sway),
       "spine":rotation(lean*.6,twist*.45,-6*cheer),
       "chest":rotation(lean*.4+1.6*breath,twist*.55,0),
       "neck":rotation(-lean*.27),
       "head":rotation(-lean*.33-12*cheer,3*breath-twist*.55,2*breath)}
    for side,s in sides:
        swing=s*sway
        lift=max(0,-s*cos(phase)) if moving else 0
        knee=5+lift*(64 if fast else 36)+9*guard
        hip=(33 if fast else 22)*swing-knee*.50
        p[side+"UpperLeg"]=rotation(hip,0,s*(3+5*guard))
        p[side+"LowerLeg"]=rotation(knee)
        p[side+"Foot"]=rotation(-hip-knee+lift*16)
        right=int(s<0)
        pitch=(34 if fast else 18)*(-swing)-3-132*right*cheer-13*guard
        elbow=13+34*fast+34*guard+14*cheer
        p[side+"UpperArm"]=rotation(pitch,-s*3,-s*(79-2*breath-14*guard-9*cheer))
        p[side+"LowerArm"]=rotation(0,-s*elbow)
        p[side+"Hand"]=rotation(0,s*6,s*5)
    bob=.026*sway*sway if moving else .004*breath
    p["root"]=[.026*sway,.934-.012*guard+bob,0]
    if action=="cast":
        yaw,tilt,arm,bend,off,knee=shot(.46*t)
        p["hips"]=rotation(0,.25*yaw)
        p["spine"]=rotation(0,.35*yaw)
        p["chest"]=mul(rotation(0,.4*yaw),rotation(tilt))
        # Invert trunk rotation in reverse order. The gaze stays on the world firing axis.
        p["neck"]=rotation(-tilt)
        p["head"]=rotation(0,-yaw)
        p["rightUpperArm"]=mul(rotation(-tilt),mul(rotation(0,-yaw),rotation(-arm,0,90)))
        p["rightLowerArm"]=rotation(0,bend)
        p["rightHand"]=rotation(0,-.28*bend)
        p["leftUpperArm"]=rotation(-off,0,-62)
        p["leftLowerArm"]=rotation(0,-38)
        for side,sign in sides:
            p[side+"UpperLeg"]=mul(rotation(0,-.25*yaw),rotation(-knee*.5-sign*9,0,sign*9))
            p[side+"LowerLeg"]=rotation(knee)
            p[side+"Foot"]=rotation(-knee*.5+sign*9)
        p["root"]=[-.015,.925-.000035*knee*knee,.002*tilt]
    return p

def clip(name,seconds):
    nodes=[]
    ids={key:i for i,key in enumerate(bones)}
    for key,(parent,pos) in bones.items():
        nodes.append(dict(name=key,translation=pos))
        if parent: nodes[ids[parent]].setdefault("children",[]).append(ids[key])
    data=bytearray()
    accessors=[]; views=[]; channels=[]; samplers=[]
    def add(rows,kind,**kw):
        start=len(data)
        for row in rows: data.extend(struct.pack("<"+"f"*len(row),*row))
        idx=len(views)
        views.append(dict(buffer=0,byteOffset=start,byteLength=len(data)-start))
        accessors.append(dict(bufferView=idx,componentType=5126,count=len(rows),type=kind,**kw))
        return idx
    count=46 if name=="cast" else ceil(seconds*30)
    frames=[pose(name,i/count) for i in range(count+1)]
    add([[seconds*i/count] for i in range(count+1)],"SCALAR",min=[0],max=[seconds])
    for key in frames[0]:
        root=key=="root"
        output=add([f[key] for f in frames],"VEC3" if root else "VEC4")
        channels.append(dict(sampler=len(samplers),target=dict(node=0 if root else ids[key],path="translation" if root else "rotation")))
        samplers.append(dict(input=0,output=output,interpolation="LINEAR"))
    ext="VRMC_vrm_animation"
    humanoid=dict(humanBones={k:dict(node=v) for k,v in ids.items()})
    doc=dict(asset=dict(version="2.0"),nodes=nodes,scene=0,scenes=[dict(nodes=[0])],
        extensionsUsed=[ext],extensions={ext:dict(specVersion="1.0",humanoid=humanoid)},
        buffers=[dict(byteLength=len(data))],bufferViews=views,accessors=accessors,
        animations=[dict(name=name,samplers=samplers,channels=channels)])
    raw=json.dumps(doc,separators=(",",":")).encode()
    raw+=b" "*(-len(raw)%4)
    return struct.pack("<4sIII4s",b"glTF",2,28+len(raw)+len(data),len(raw),b"JSON")+raw+struct.pack("<I4s",len(data),b"BIN\0")+data

durations=dict(tiny=1.04,short=1.0,tiny_loaded=1.04,short_loaded=1.0,hold=2.0,idle=3.6,guard=1.6,walk=.96,run=.66,turn=.42,turn_loaded=.42,pickup=.55,carry=.96,hurry=.66,offer=.62,cast=.46,victory=1.15)
def regular_file(name):
    entry=ZipInfo(name)
    entry.create_system=3
    entry.external_attr=0o100644 << 16
    return entry

if __name__=="__main__":
    out=Path(sys.argv[1])
    out.parent.mkdir(parents=True,exist_ok=True)
    game="cinderia-companion.cinderia"
    lines=['[animpack]','name = "Cinderia • Ember Waltz"','kind = "vrm"',
           f'uid = "{game}/moves"',f'owner = "integration:{game}"',f'games = ["{game}"]',
           'version = "0.2.9"','','[parameters]']
    for key in ["in_battle","assisting","fetching","carrying","airborne",*["ci_"+n for n in durations]]:
        lines.append(f'{key} = {{type="bool", default=false}}')
    lines.append('speed = {type="float", default=0.0}')
    with ZipFile(out,"w") as z:
        for name,d in durations.items():
            key="ci_"+name
            loop=str(name in small_steps or name in ("idle","guard","walk","run","carry","hurry","turn","turn_loaded")).lower()
            path=f"clips/{name}.vrma"
            z.writestr(regular_file(path),clip(name,d))
            lines += ["","[[clips]]",f'name = "{key}"',f'file = "{path}"',f'loop = {loop}',"fade = 0.035" if name=="cast" else "fade = 0.055" if name.startswith("turn") else "fade = 0.14" if name in ("carry","hurry","offer") else "fade = 0.09",
                      f"[states.{key}]",f'clip = "{key}"',f"[[states.{key}.transitions]]",
                      f'when = ["!{key}"]','to = "@default"',"[[any]]",f'id = "{key}-on"',f'when = ["{key}"]',f'to = "{key}"']
        z.writestr(regular_file("animpack.toml"),"\n".join(lines)+"\n")

        # Catalogue bundle index is the last entry, excluding itself.
        index = {}
        for filename in sorted(z.namelist()):
            data = z.read(filename)
            index[filename] = dict(size=len(data),sha256="sha256:"+hashlib.sha256(data).hexdigest())
        manifest = dict(format="astra.animpack",format_version=1,schema=5,kind="vrm",
                        generator="AstraCinderia/tools/moves.py",files=index)
        z.writestr(regular_file("astrachar.json"),json.dumps(manifest,sort_keys=True))
