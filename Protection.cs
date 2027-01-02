using System.Text.Json;

internal sealed record AttackEntry(long At,string Level,string Message,int Count,int Sources);
internal sealed record ProtectionView(bool Enabled,string Sensitivity,int Recovery,bool Automatic,long RecoverAt,
    long Low,long Medium,long Critical,AttackEntry[] History);

// One per account, including while the operator pauses hosting. Never expose addresses in this history.
internal sealed class AttackProtection
{
    readonly string path;
    internal readonly string Marker;
    internal Func<long> Ticks=()=>Environment.TickCount64;
    internal Func<long> Utc=()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    readonly object sync=new();
    ProtectionView view=new(true,"normal",0,false,0,0,0,0,[]);
    bool dirty;
    internal AttackProtection(string? directory){
        string root=Path.GetDirectoryName(PhoneAccess.AccountFile(directory))!;
        path=Path.Combine(root,"protection.json");
        Marker=Path.Combine(root,"lockdown.flag");
        try{
            using var f=File.OpenRead(path);
            if(f.Length>131072)throw new InvalidDataException();
            var v=JsonSerializer.Deserialize<ProtectionView>(f);
            if(v==null||v.History==null||v.History.Length>60||v.History.Any(e=>e==null||e.Message==null||e.Level==null)
                ||v.Sensitivity is not ("low" or "normal" or "high")||v.Recovery is not (0 or 5 or 15 or 30))
                throw new InvalidDataException();
            view=v with {Automatic=false,RecoverAt=0};
        }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){
            view=view with {Enabled=false};
            Add("Manual","Cannot read protection settings. Check storage and save your settings.",0,0);
        }
    }
    internal ProtectionView Read(){lock(sync)return view;}
    static void Write(string file,byte[] data){
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp=file+".tmp";
        try{
            using(var output=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){
                output.Write(data);output.Flush(true);
            }
            File.Move(temp,file,true);
        }finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal void LoadMarker(){
        lock(sync){
            view=view with{Automatic=false,RecoverAt=0};
            if(!view.Enabled)return;
            try{
                using var file=File.OpenRead(Marker);
                if(file.Length>100)return;
                string[] fields=new StreamReader(file).ReadToEnd().Split(' ');
                if(fields.Length==2&&fields[0]=="automatic"&&long.TryParse(fields[1],out long due)
                    &&due>=0&&due<=253402300799999L)
                    view=view with{Automatic=true,RecoverAt=view.Recovery==0?0:due};
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal void Mark(bool automatic){
        lock(sync){
            long due=automatic&&view.Recovery!=0?Utc()+view.Recovery*60000L:0;
            view=view with{Automatic=automatic,RecoverAt=due};
            Write(Marker,System.Text.Encoding.ASCII.GetBytes(automatic?"automatic "+due:"manual"));
        }
    }
    internal void Defer(){
        lock(sync){
            long due=Utc()+60000;
            Write(Marker,System.Text.Encoding.ASCII.GetBytes("automatic "+due));
            view=view with{RecoverAt=due};
        }
    }
    internal void Clear(){lock(sync)view=view with{Automatic=false,RecoverAt=0};}
    internal void Configure(string[] fields){
        if(fields.Length!=4||fields[1] is not ("0" or "1")||fields[2] is not ("low" or "normal" or "high")
            ||fields[3] is not ("0" or "5" or "15" or "30"))
            throw new ArgumentException("Invalid protection settings.");
        lock(sync){
            var old=view;
            var next=old with{Enabled=fields[1]=="1",Sensitivity=fields[2],Recovery=int.Parse(fields[3])};
            bool change=old.Automatic&&(!next.Enabled||old.Recovery!=next.Recovery);
            // Write a manual hold first. Interrupted settings updates fail closed.
            if(change){Mark(false);next=next with{Automatic=false,RecoverAt=0};}
            Write(path,JsonSerializer.SerializeToUtf8Bytes(next));
            view=next;dirty=false;
            if(change&&next.Enabled&&next.Recovery!=0)Mark(true);
        }
    }
    internal void Add(string level,string message,int count,int sources){
        lock(sync){
            var v=view;
            view=v with{Low=v.Low+(level=="Low"?1:0),Medium=v.Medium+(level=="Medium"?1:0),
                Critical=v.Critical+(level=="Critical"?1:0),
                History=v.History.Prepend(new AttackEntry(Utc(),level,message,count,sources)).Take(60).ToArray()};
            dirty=true;
        }
    }
    internal void Flush(){
        lock(sync){
            if(!dirty)return;
            Write(path,JsonSerializer.SerializeToUtf8Bytes(view));
            dirty=false;
        }
    }
}
