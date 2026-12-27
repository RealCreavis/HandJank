"""Windows integration test. Uses disposable files and loopback servers only."""
import secrets
import subprocess
import tempfile
import threading
import sys

from http.server import HTTPServer,BaseHTTPRequestHandler
import json,pathlib,urllib.parse as u

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        route=u.urlsplit(self.path)
        q=u.parse_qs(route.query)
        if route.path=='/api/v3/movie/lookup':
            if self.headers.get('X-Api-Key')!='fixture-radarr':
                return self.send_error(401)
            term=q.get('term', [''])[0]
            movies={
                'Avengers Endgame (2019)': dict(title='Avengers: Endgame', year=2019, tmdbId=299534,
                                              genres=['Adventure','Science Fiction','Action']),
                'No Folder (2025)': dict(title='No Folder', year=2025, tmdbId=1002, genres=['Music','Action'])
            }
            return self.json_response([movies[term]] if term in movies else [])
        auth = self.headers.get('Authorization', '')
        if (not auth.startswith('MediaBrowser ') or 'Token="fixture-token"' not in auth
                or 'X-Emby-Token' in self.headers or 'api_key' in q):
            return self.send_error(401)
        key=q.get('SearchTerm',[''])[0]
        items=[]
        if route.path=='/test/Items':
            if key in ('The Institute','Existing Show'):
                items=[dict(Id=('1' if key=='The Institute' else '2')*32,Name=key,Path='/srv/Shows/'+key)]
            elif key=='Existing Film':
                items=[dict(Id='3'*32,Name=key,ProductionYear=2024,RunTimeTicks=900000000,MediaSources=[dict(Path='/srv/Movies/Existing Film/file.mkv',MediaStreams=[dict(Type='Video',Width=1920,Height=1080)])])]
            elif key=='Ambiguous':
                items=[dict(Id='4'*32,Name=key),dict(Id='5'*32,Name=key)]
        elif route.path.startswith('/test/Shows/'):
            assert q['season']==['2']
            if '2'*32 in route.path:
                items=[dict(Name='Already Here',IndexNumber=5,IndexNumberEnd=6,ParentIndexNumber=2,Path='/srv/Shows/Existing Show/Season 2/S02E05E06.mkv',RunTimeTicks=450000000,MediaStreams=[dict(Type='Video',Width=1280,Height=720)])]
        else:
            return self.send_error(404)
        self.json_response(dict(Items=items,TotalRecordCount=len(items)))

    def json_response(self, payload):
        data=json.dumps(payload).encode()
        self.send_response(200)
        self.send_header('Content-Type','application/json')
        self.send_header('Content-Length',str(len(data)))
        self.end_headers()
        self.wfile.write(data)

import asyncio,asyncssh,pathlib,os

class Server(asyncssh.SSHServer):
    def begin_auth(self,user):return True
    def password_auth_supported(self):return True
    def validate_password(self,user,password):return user=="sample" and password==secret
class Store(asyncssh.SFTPServer):
    def rename(self,old,new):
        if b'Race Movie' in new:
            (root/'remote'/'Movies'/pathlib.Path(new.decode()).stem/pathlib.Path(new.decode()).name).write_bytes(b'other')
        return super().rename(old,new)
    def read(self,handle,offset,size):
        data=super().read(handle,offset,size)
        if 'Corrupt Movie' in str(handle.name) and data and offset==0:
            return bytes([data[0]^1])+data[1:]
        return data

async def main():
    here=pathlib.Path(__file__).resolve().parent
    project=here/"MergeTests.csproj"
    subprocess.run(["dotnet","build",str(project),"--nologo"],check=True)
    for sub in ["remote/Movies","remote/Shows","input"]:
        (root/sub).mkdir(parents=True)
    subprocess.run(["ffmpeg","-loglevel","error","-nostdin","-f","lavfi","-i",
        "color=c=teal:size=1280x720:rate=24","-t","18","-c:v","libx264","-preset","ultrafast",
        "-threads","3",str(root/"input"/"The.Institute.S02E06.mkv")],check=True)
    server=HTTPServer(("127.0.0.1",0),Handler)
    (root/"apiport").write_text(str(server.server_port))
    threading.Thread(target=server.serve_forever,daemon=True).start()
    key=asyncssh.generate_private_key("ssh-ed25519")
    async with asyncssh.create_server(Server,"127.0.0.1",0,server_host_keys=[key],
        sftp_factory=lambda ch:Store(ch,chroot=os.fsencode(root/"remote"))) as service:
        (root/"port").write_text(str(service.get_port()))
        (root/"fingerprint").write_text(key.get_fingerprint("sha256"))
        (root/"password").write_text(secret)
        for i in range(int(sys.argv[1]) if len(sys.argv)>1 else 1):
            print(f"Verification pass {i+1}",flush=True)
            proc=await asyncio.create_subprocess_exec("dotnet","run","--no-build","--project",str(project),"--",str(root))
            if await proc.wait():
                raise RuntimeError("Merge verification failed")
    server.shutdown()
    server.server_close()

if __name__ == "__main__":
    secret=secrets.token_urlsafe(32)
    with tempfile.TemporaryDirectory(prefix="HandJank-Merge-") as scratch:
        root=pathlib.Path(scratch)
        asyncio.run(main())
