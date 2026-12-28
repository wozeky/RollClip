"""Train a small local headshot glyph filter on synthetic masks. No game assets."""
import numpy as np
rng = np.random.default_rng(42)
y,x = np.mgrid[-5:6,-5:6] / 5
def batch(n,kind):
    def val(a,b): return rng.uniform(a,b,(n,1,1))
    a,b = abs(x + val(-.10,.10)),abs(y + val(-.10,.10))
    u,v = np.minimum(a,b),np.maximum(a,b)
    cross=(u<val(.08,.17))&(v>val(.21,.39))
    diagonals=(u>val(.23,.37))&(u+v>val(.84,1.05))&(u+v<val(1.14,1.36))
    masks=[cross|diagonals,cross,diagonals,(u<.1)|(v>.88),
           (u<.14)&(v>.5),abs(u-v)<.17, (a*a+b*b<1)&(a*a+b*b>.6),
           (a<val(0,1))&(b<val(0,1)),(a>.3)&(b>.3)]
    mask=masks[kind].astype(float)
    return (mask*val(.65,1)+rng.normal(.0,.18,mask.shape)).clip(0,1)
data=np.concatenate([batch(3600 if i==0 else 450,i) for i in range(9)])
labels=np.arange(len(data))<3600
features=data.reshape(len(data),-1)
# Equal weights for symmetric pixels.
features=features.reshape(-1,11,11)
features=(features+features.transpose(0,2,1))/2
features=(features+features[:,::-1,:])/2
features=(features+features[:,:,::-1])/2
features=np.column_stack([features.reshape(len(data),-1),np.ones(len(data))])
weights=np.linalg.solve(features.T@features+np.eye(122)*6,features.T@labels)
print(', '.join(map(str,np.rint(weights*1000).astype(int))))
