internal sealed partial class RoomServer
{
    string lockdownFile=>admin.Protection.Marker;
    volatile bool locked;
    internal bool Lockdown=>locked;
    static bool HasLockdown(string path){
        try{File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException){return true;}
    }
    internal void ConfigureProtection(string[] fields){
        lock(gate){
            if(disposing)throw new InvalidOperationException("Server is closing.");
            var old=admin.Protection.Read();
            admin.Protection.Configure(fields);
            if(old.Sensitivity!=admin.Protection.Read().Sensitivity)ResetDetection();
        }
    }
    internal void SetLockdown(bool enable)=>ChangeLockdown(enable,false);
    void ChangeLockdown(bool enable,bool automatic){
        lock(gate){
            if(disposing)throw new InvalidOperationException("Server is closing.");
            var protection=admin.Protection;
            if(enable){
                if(automatic&&(locked||!Hosting))return;
                bool announce=!locked&&stopping;
                locked=true;
                try{
                    protection.Mark(automatic);
                    if(!automatic)protection.Add("Manual","Operator activated emergency lockdown.",0,0);
                }finally{
                    // Cut off gameplay even if the persistent marker cannot be written.
                    SetHosting(false);
                    ResetDetection();
                    if(announce)PublishWatch("lockdown");
                }
            }else{
                if(!locked)throw new InvalidOperationException("No lockdown to restore.");
                if(Directory.Exists(lockdownFile))throw new IOException("Check the lockdown marker.");
                try{File.Delete(lockdownFile);}catch(DirectoryNotFoundException){}
                if(HasLockdown(lockdownFile))throw new IOException("Lockdown could not be cleared.");
                protection.Clear();
                locked=false;
                try{SetHosting(true);}
                catch{SetLockdown(true);throw;}
                ResetDetection();
                protection.Add("Recovery",automatic?"Hosting restored by recovery timer.":"Operator restored hosting.",0,0);
            }
            FlushProtection();
        }
    }
    long lastStorageFailure;
    void FlushProtection(){
        try{admin.Protection.Flush();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){StorageFailure();}
    }
    void StorageFailure(){
        long now=Environment.TickCount64;
        if(lastStorageFailure!=0&&now-lastStorageFailure<60000)return;
        lastStorageFailure=now;
        const string issue="Protection storage unavailable. Check disk and permissions.";
        Log(issue);Policy.Report("127.0.0.1",issue);
    }
}
