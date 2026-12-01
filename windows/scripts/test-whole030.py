"""A2: compare exact finished bytes, including capitals and punctuation. Fictional fixtures only."""
import argparse,array,json,struct,subprocess,random,wave
from pathlib import Path
p=argparse.ArgumentParser()
for x in ['old','new','model','fixtures']:p.add_argument('--'+x,required=True)
p.add_argument("--noise-out")
a=p.parse_args()
class Worker:
 def __init__(self,exe,version):
  self.p=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL)
  self.send(struct.pack('<III',0x32574650,8,4)+self.text(a.model)+self.text(''))
  assert self.kind()==1;self.read(8);assert self.num()==version
 def read(self,n):
  b=self.p.stdout.read(n);assert len(b)==n;return b
 def num(self):return struct.unpack('<I',self.read(4))[0]
 def kind(self):
  k=self.num()
  while k==6:k=self.num()
  return k
 def text(self,s):b=s.encode();return struct.pack('<I',len(b))+b
 def send(self,b):self.p.stdin.write(b);self.p.stdin.flush()
 def whole(self,wav):
  self.send(struct.pack('<I',0x31514650)+self.text(str(wav))+self.text('en')+self.text(''))
  assert self.kind()==2;b=self.read(self.num());self.read(28);return b
 def close(self):self.p.kill();self.p.wait()
old=Worker(a.old,4);new=Worker(a.new,5);total=0
try:
 for wav in sorted(Path(a.fixtures).glob('*.wav')):
  if not wav.stem.startswith(('short-','medium-','minute-','long')):continue
  if a.noise_out:
   if not wav.stem.startswith(('short-','medium-')):continue
   with wave.open(str(wav)) as w:
    assert w.getframerate()==16000 and w.getnchannels()==1 and w.getsampwidth()==2
    pcm=array.array('h',w.readframes(w.getnframes()))
   rng=random.Random(7)
   pcm=array.array('h',(max(-32768,min(32767,x+round(rng.gauss(0,0.0005*32768)))) for x in pcm))
   pcm.extend(round(rng.gauss(0,0.0015*32768)) for _ in range(11200))
   folder=Path(a.noise_out);folder.mkdir(parents=True,exist_ok=True);wav=folder/(wav.stem+'-noise.wav')
   with wave.open(str(wav),'wb') as w:w.setnchannels(1);w.setsampwidth(2);w.setframerate(16000);w.writeframes(pcm.tobytes())
  b=old.whole(wav);n=new.whole(wav);same=b==n;total+=1
  print(json.dumps(dict(fixture=wav.name,byteIdentical=same)),flush=True)
  assert same,'finished bytes changed'
 assert total>=10
 print('A2 exact whole-recording bytes PASS',total)
finally:old.close();new.close()
