"""Sequential loopback benchmark against a private production-hosted Pulse process."""
import argparse
import gzip
import http.client
import json
import math
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time

from corpus import templates

def p95(samples):
    return round(sorted(samples)[math.ceil(0.95*len(samples))-1], 3)

def run(dll, seconds):
    assert 5 <= seconds <= 3600
    with tempfile.TemporaryDirectory(prefix="pulse-http-") as data:
        with socket.socket() as sock:
            sock.bind(("127.0.0.1",0))
            port = sock.getsockname()[1]
        token=secrets.token_hex(32)
        env={k:v for k,v in os.environ.items() if not k.startswith("PULSE_")}
        env.update(PULSE_DATA=data,PULSE_CLUSTER="0",PULSE_TOKEN=token,PULSE_SEED="0",
                   ASPNETCORE_URLS=f"http://127.0.0.1:{port}")
        child=subprocess.Popen(["dotnet",str(dll.resolve())],cwd=Path(__file__).resolve().parents[1]/"Server",
            env=env,stdout=subprocess.DEVNULL)
        http=http_connection(port)
        try:
            headers={"Authorization":"Bearer "+token}
            def get(url):
                http.request("GET",url,headers=headers)
                response=http.getresponse()
                raw=response.read()
                assert response.status==200,(response.status,raw[:100])
                return json.loads(raw)
            for i in range(200):
                if child.poll() is not None:
                    raise RuntimeError("Host exited")
                try:
                    if get("/health")["status"]=="ready":
                        break
                except OSError:
                    http.close()
                    time.sleep(.25)
            else:
                raise RuntimeError("Boot timeout")
            usage=lambda:get("/api/usage?project=prod")
            before=usage()
            template=templates()
            first=int(time.time())-seconds
            sizes=[0,0]
            start=time.perf_counter()
            timings=[]
            accepted=0
            for i in range(seconds):
                docs=template.replace(b"SECONDS",str(first+i).encode()).splitlines()
                for kind,doc in zip(["logs","traces","metrics"],docs,strict=True):
                    payload=gzip.compress(doc,compresslevel=1)
                    sizes[0]+=len(doc)
                    sizes[1]+=len(payload)
                    t=time.perf_counter()
                    http.request("POST","/v1/"+kind,payload,{**headers,"Content-Type":"application/json","Content-Encoding":"gzip"})
                    response=http.getresponse()
                    response.read()
                    assert response.status==200,response.status
                    accepted+=int(response.getheader("x-pulse-accepted"))
                    timings.append((time.perf_counter()-t)*1000)
            elapsed=time.perf_counter()-start
            after=usage()
            assert accepted==after["storage"]["events"]==seconds*1000
            query={}
            for kind,path in [("logs","search?kind=log&text=checkout&limit=100"),("metrics","aggregate?kind=metric&step=5000")]:
                samples=[]
                for i in range(21):
                    end=first*1000+seconds*1000-i*12
                    lower=max(first*1000,end-60000)
                    t=time.perf_counter()
                    result=get(f"/api/{path}&project=prod&from={lower}&to={end}")
                    assert result
                    if i:
                        samples.append((time.perf_counter()-t)*1000)
                query[kind]=p95(samples)
            return dict(phase="loopback_otlp_http_gzip",configuration=dll.parent.parent.name,accepted=accepted,requests=len(timings),
                seconds=round(elapsed,3),throughput=round(accepted/elapsed,2),exportP95Ms=p95(timings),
                serverCpuSeconds=round(after["cpuSeconds"]-before["cpuSeconds"],3),residentAfterBytes=after["workingSet"],
                storageBytes=after["storage"]["bytes"],rawBytes=sizes[0],gzipBytes=sizes[1],readP95Ms=query)
        finally:
            http.close()
            if child.poll() is None:
                child.terminate()
                child.wait(timeout=20)

def http_connection(port):
    return http.client.HTTPConnection("127.0.0.1",port,timeout=60)

if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dll",type=Path,default=Path("Server/bin/Debug/net10.0/Server.dll"))
    parser.add_argument("--seconds",type=int,default=100)
    args=parser.parse_args()
    print(json.dumps(run(args.dll,args.seconds)))
