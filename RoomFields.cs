using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

// Replace whole snapshots under the server lock. Never mutate a published dictionary.
[JsonConverter(typeof(RoomFieldsConverter))]
internal sealed class RoomFields : Dictionary<string,int> {
    internal static bool KeyAllowed(string key) =>
        key.Length is >=1 and <=12 && key[0] is >= 'a' and <= 'z' &&
        key.All(c=>c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
    public bool Valid => Count<=4 && Keys.All(KeyAllowed);
}

internal sealed class RoomFieldsConverter : JsonConverter<RoomFields> {
    public override bool HandleNull=>true;
    public override RoomFields Read(ref Utf8JsonReader r,Type type,JsonSerializerOptions options){
        if(r.TokenType!=JsonTokenType.StartObject)throw new JsonException();
        var result=new RoomFields();
        while(r.Read()){
            if(r.TokenType==JsonTokenType.EndObject)return result;
            if(r.TokenType!=JsonTokenType.PropertyName||result.Count>=4)throw new JsonException();
            var key=r.GetString()!;
            if(!RoomFields.KeyAllowed(key)||!r.Read()||r.TokenType!=JsonTokenType.Number||
               !r.TryGetInt32(out int value)||!result.TryAdd(key,value))throw new JsonException();
        }
        throw new JsonException();
    }
    public override void Write(Utf8JsonWriter w,RoomFields fields,JsonSerializerOptions options){
        if(fields is null){w.WriteNullValue();return;}
        w.WriteStartObject();
        foreach(var pair in fields)w.WriteNumber(pair.Key,pair.Value);
        w.WriteEndObject();
    }
}

internal sealed partial class RoomServer {
    static RoomFields? UpdatedFields(HttpRequest request,RoomFields? previous){
        var header=request.Headers["X-RelayHub-Fields"];
        if(header.Count!=1||header[0] is not string value||value.Length>256)return previous;
        try{return JsonSerializer.Deserialize<RoomFields>(value) is {Count:>0} fields ? fields : null;}
        catch(JsonException){return previous;}
    }
    static void UpdateFields(Room room,HttpRequest request){
        if(room.Code==null)room.Fields=UpdatedFields(request,room.Fields);
    }
    static void UpdateFields(Presence p,HttpRequest request){
        p.Row=p.Row with {Fields=UpdatedFields(request,p.Row.Fields)};
    }
    static bool ConsumeFields(Room room,ReadOnlyMemory<byte> text,bool host){
        if(!host||room.Code!=null||text.Length>512)return false;
        try{
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=3});
            var obj=doc.RootElement;
            if(obj.ValueKind!=JsonValueKind.Object||obj.EnumerateObject().Count()!=2||
               !obj.TryGetProperty("event",out var kind)||kind.ValueKind!=JsonValueKind.String||
               !kind.ValueEquals("fields")||!obj.TryGetProperty("fields",out var payload))return false;
            var next=payload.Deserialize<RoomFields>();
            room.Fields=next is {Count:>0}?next:null;
            return true;
        }catch(JsonException){return false;}
    }
}
