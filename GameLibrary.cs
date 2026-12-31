using System.Text.RegularExpressions;
internal sealed record GameProfile(string Game,int Version){
    public override string ToString()=>$"{Game}   /   v{Version}";
    public void Validate(){
        if(string.IsNullOrEmpty(Game)||!Regex.IsMatch(Game,@"\A[a-z0-9_-]{1,32}\z")||Version is <1 or >65535)
            throw new ArgumentException("Use 1–32 lowercase letters, digits, _ or - and a version from 1 to 65535.");
    }
}
