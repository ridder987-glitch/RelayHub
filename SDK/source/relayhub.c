#include "relayhub.h"
#include <stdio.h>
#include <string.h>

/* Strict ASCII schema, including ASP.NET's JSON escapes. */
typedef struct { const uint8_t *s,*end; } cursor;
static int hex(int c){
    return c>='0'&&c<='9'?c-'0':c>='a'&&c<='f'?c-'a'+10:c>='A'&&c<='F'?c-'A'+10:-1;
}
static int key(const char *s,size_t len){
    if(!s||strlen(s)!=len)return 0;
    while(*s)if(hex(*s++)<0)return 0;
    return 1;
}
static int name_ok(const char *s){
    int any=0;
    if(!s||strlen(s)>32)return 0;
    for(;*s;s++){if(*s<32||*s>126||*s=='"'||*s=='\\')return 0;any|=*s!=' ';}
    return any;
}
static int take(cursor *j,uint8_t ch){
    while(j->s<j->end && *j->s && strchr(" \t\r\n",*j->s))j->s++;
    if(j->s==j->end||*j->s!=ch)return 0;
    j->s++;return 1;
}
static int string(cursor *j,char *p,size_t space){
    if(!take(j,'"'))return 0;
    while(j->s<j->end){
        int ch=*j->s++;
        if(ch=='"'){*p=0;return 1;}
        if(ch=='\\'){
            if(j->s==j->end)return 0;
            ch=*j->s++;
            if(ch=='u'){
                ch=0;
                for(int i=0;i<4;i++){
                    if(j->s==j->end)return 0;
                    int d=hex(*j->s++);
                    if(d<0)return 0;
                    ch=16*ch+d;
                }
            }else if(ch!='/')return 0;
        }
        if(ch<32||ch>126||space<=1)return 0;
        *p++=(char)ch;space--;
    }
    return 0;
}
static int number(cursor *j,unsigned *n){
    for(unsigned i=0;i<=8;i++)if(take(j,(uint8_t)('0'+i))){*n=i;return 1;}
    return 0;
}
static int field_key(const rh_field *f,size_t i){
    const char *s=f[i].key;
    if(!memchr(s,0,sizeof f[i].key)||*s<'a'||*s>'z'||
        strspn(s,"abcdefghijklmnopqrstuvwxyz0123456789_")!=strlen(s))return 0;
    for(size_t k=0;k<i;k++)if(!strcmp(s,f[k].key))return 0;
    return 1;
}
int rh_fields_json(char out[RH_FIELDS_JSON],const rh_field *f,size_t n){
    if(!out||n>RH_FIELDS||(!f&&n))return RH_INVALID;
    for(size_t i=0;i<n;i++)if(!field_key(f,i))return RH_INVALID;
    size_t used=0;
    out[used++]='{';
    for(size_t i=0;i<n;i++){
        int k=snprintf(out+used,RH_FIELDS_JSON-used,"%s\"%s\":%ld",i?",":"",f[i].key,(long)f[i].value);
        if(k<0||(size_t)k>=RH_FIELDS_JSON-used-1)return RH_INVALID;
        used+=(size_t)k;
    }
    out[used++]='}';out[used]=0;
    return RH_OK;
}
static int signed_number(cursor *j,int32_t *out){
    int negative=take(j,'-');
    const uint8_t *start=j->s;
    uint32_t n=0,limit=(uint32_t)INT32_MAX+(unsigned)negative;
    while(j->s<j->end && *j->s>='0' && *j->s<='9'){
        unsigned digit=*j->s++-'0';
        if(n>(limit-digit)/10)return 0;
        n=n*10+digit;
    }
    if(start==j->s||(*start=='0'&&j->s-start>1))return 0;
    *out=n>INT32_MAX?INT32_MIN:negative?-(int32_t)n:(int32_t)n;
    return 1;
}
static int read_fields(cursor *j,rh_room *r){
    if(!take(j,'{'))return 0;
    if(take(j,'}'))return 1;
    do{
        if(r->field_count>=RH_FIELDS)return 0;
        rh_field *f=&r->fields[r->field_count];
        if(!string(j,f->key,sizeof f->key)||!field_key(r->fields,r->field_count)||
           !take(j,':')||!signed_number(j,&f->value))return 0;
        r->field_count++;
    }while(take(j,','));
    return take(j,'}');
}
static int object(cursor *j,rh_room *r,rh_session *s,int details){
    if(r)memset(r,0,sizeof *r);
    unsigned fields=0;
    char k[16],*id=r?r->id:s->id;
    if(!take(j,'{'))return 0;
    do{
        if(!string(j,k,sizeof k)||!take(j,':'))return 0;
        unsigned bit=0;
        if(!strcmp(k,"id")&&string(j,id,13)&&key(id,12))bit=1;
        else if(!strcmp(k,"capacity")&&number(j,r?&r->capacity:&s->capacity))bit=2;
        else if(r){
            if(!strcmp(k,"name")&&string(j,r->name,33)&&name_ok(r->name))bit=4;
            else if(!strcmp(k,"players")&&number(j,&r->players))bit=8;
            else if(details&&!strcmp(k,"fields")&&read_fields(j,r))bit=16;
        }else{
            if(!strcmp(k,"token")&&string(j,s->token,65)&&key(s->token,64))bit=4;
            else if(!strcmp(k,"slot")&&number(j,&s->slot))bit=8;
            else if(!strcmp(k,"code")&&string(j,s->code,9)&&(!s->code[0]||key(s->code,8)))bit=16;
        }
        if(!bit||(fields&bit))return 0;
        fields|=bit;
    }while(take(j,','));
    if(!take(j,'}'))return 0;
    return r?(fields==15||fields==31)&&r->capacity>=2&&r->players>0&&r->players<=r->capacity:
        fields==31&&s->capacity>=2&&s->slot<s->capacity;
}
static int done(cursor *j){return !take(j,0)&&j->s==j->end;}
static void clear(void *p,size_t n){volatile uint8_t *b=p;while(n--)*b++=0;}
void rh_forget(rh_client *c){
    if(c){clear(&c->session,sizeof c->session);clear(c->reply,sizeof c->reply);c->members=c->resume_pending=0;}
}
int rh_init(rh_client *c,rh_request request,void *ctx,const char *game,int version){
    if(!c||!request||!game||!*game||strlen(game)>32||version<1||
       strspn(game,"abcdefghijklmnopqrstuvwxyz0123456789_-")!=strlen(game))return RH_INVALID;
    memset(c,0,sizeof *c);
    c->request=request;c->ctx=ctx;strcpy(c->game,game);c->version=version;
    return RH_OK;
}
static int call(rh_client *c,const char *path,const char *token,const void *body,size_t len,int binary,cursor *reply){
    size_t n=RH_REPLY;
    int rc=c->request(c->ctx,path,token,body,len,binary,c->reply,&n);
    if(rc!=200)return rc?rc:RH_IO;
    if(n>RH_REPLY)return RH_PROTOCOL;
    reply->s=c->reply;reply->end=c->reply+n;
    return RH_OK;
}
static int list(rh_client *c,rh_room rooms[RH_LIMIT],size_t *count,int details){
    char path[100],k[12];cursor j;size_t n=0;
    if(!c||!c->request||!rooms||!count)return RH_INVALID;
    *count=0;
    snprintf(path,sizeof path,"/v2/rooms?game=%s&version=%d%s",c->game,c->version,details?"&details=1":"");
    int rc=call(c,path,NULL,NULL,0,0,&j);if(rc)return rc;
    if(!take(&j,'{')||!string(&j,k,sizeof k)||strcmp(k,"rooms")||!take(&j,':')||!take(&j,'['))return RH_PROTOCOL;
    if(!take(&j,']')){
        do{if(n==RH_LIMIT||!object(&j,rooms+n++,NULL,details))return RH_PROTOCOL;}while(take(&j,','));
        if(!take(&j,']'))return RH_PROTOCOL;
    }
    if(!take(&j,'}')||!done(&j))return RH_PROTOCOL;
    *count=n;return RH_OK;
}
int rh_list(rh_client *c,rh_room rooms[RH_LIMIT],size_t *count){
    return list(c,rooms,count,0);
}
int rh_list_details(rh_client *c,rh_room rooms[RH_LIMIT],size_t *count){
    return list(c,rooms,count,1);
}
static int enter(rh_client *c,const char *path,const char *body,const char *id){
    cursor j;rh_session s={0};
    int rc=call(c,path,NULL,body,strlen(body),0,&j);
    if(!rc){
        if(!object(&j,NULL,&s,0)||!done(&j)||(id?(!s.slot||strcmp(id,s.id)):s.slot!=0))rc=RH_PROTOCOL;
        else c->session=s;
    }
    clear(&s,sizeof s);clear(c->reply,sizeof c->reply);return rc;
}
int rh_create(rh_client *c,const char *name,unsigned capacity,int priv){
    if(!c||!c->request||c->session.id[0]||!name_ok(name)||capacity<2||capacity>8)return RH_INVALID;
    char body[192];
    snprintf(body,sizeof body,"{\"game\":\"%s\",\"version\":%d,\"name\":\"%s\",\"capacity\":%u,\"private\":%s}",
             c->game,c->version,name,capacity,priv?"true":"false");
    return enter(c,"/v2/rooms",body,NULL);
}
int rh_create_with_fields(rh_client *c,const char *name,unsigned capacity,const rh_field *f,size_t count){
    char fields[RH_FIELDS_JSON],body[320];
    if(!c||!c->request||c->session.id[0]||!name_ok(name)||capacity<2||capacity>8||
       rh_fields_json(fields,f,count))return RH_INVALID;
    snprintf(body,sizeof body,"{\"game\":\"%s\",\"version\":%d,\"name\":\"%s\",\"capacity\":%u,\"private\":false,\"fields\":%s}",
             c->game,c->version,name,capacity,fields);
    return enter(c,"/v2/rooms",body,NULL);
}
static int ack(cursor *j,const rh_session *session){
    unsigned flags=0,players=0,slot=0,capacity=0;
    if(!take(j,'{'))return 0;
    do{
        char k[16];unsigned bit=0;
        if(!string(j,k,sizeof k)||!take(j,':'))return 0;
        if(!strcmp(k,"ok")&&take(j,'t')&&j->end-j->s>=3&&!memcmp(j->s,"rue",3)){j->s+=3;bit=1;}
        else if(session&&!strcmp(k,"slot")&&number(j,&slot))bit=2;
        else if(session&&!strcmp(k,"capacity")&&number(j,&capacity))bit=4;
        else if(session&&!strcmp(k,"players")&&number(j,&players))bit=8;
        if(!bit||(flags&bit))return 0;
        flags|=bit;
    }while(take(j,','));
    if(!take(j,'}')||!done(j))return 0;
    if(!session)return flags==1;
    return flags==15&&slot==session->slot&&capacity==session->capacity&&players>0&&players<=capacity;
}
int rh_set_fields(rh_client *c,const rh_field *f,size_t count){
    char fields[RH_FIELDS_JSON],body[160],path[64];cursor j;
    if(!c||!c->request||!c->session.id[0]||c->session.slot||c->session.code[0]||
       rh_fields_json(fields,f,count))return RH_INVALID;
    snprintf(path,sizeof path,"/v2/rooms/%s/fields",c->session.id);
    snprintf(body,sizeof body,"{\"fields\":%s}",fields);
    int rc=call(c,path,c->session.token,body,strlen(body),0,&j);
    if(rc)return rc;
    return ack(&j,NULL)?RH_OK:RH_PROTOCOL;
}
int rh_join(rh_client *c,const char *id,const char *code){
    if(!c||!c->request||c->session.id[0]||!key(id,12)||(code&&*code&&!key(code,8)))return RH_INVALID;
    char path[64],body[128];
    snprintf(path,sizeof path,"/v2/rooms/%s/join",id);
    snprintf(body,sizeof body,"{\"game\":\"%s\",\"version\":%d,\"code\":\"%s\"}",c->game,c->version,code?code:"");
    int rc=enter(c,path,body,id);clear(body,sizeof body);return rc;
}
void rh_auto_resume(rh_client *c,int enabled){
    if(c){
        c->auto_resume=enabled!=0;
        if(!enabled)c->resume_pending=0;
    }
}
int rh_resume(rh_client *c){
    if(!c||!c->request||!c->session.id[0])return RH_INVALID;
    char path[64];cursor j;
    snprintf(path,sizeof path,"/v2/rooms/%s/resume",c->session.id);
    int rc=call(c,path,c->session.token,"",0,0,&j);
    if(rc){if(rc==403||rc==404||rc==410)rh_forget(c);return rc;}
    if(!ack(&j,&c->session))return RH_PROTOCOL;
    c->members=c->resume_pending=0;
    return RH_OK;
}
static int recover(rh_client *c){
    c->resume_pending=1;
    int rc=rh_resume(c);
    return rc?rc:RH_RESUMED;
}
int rh_sync(rh_client *c,const void *data,size_t len,rh_receive fn,void *ctx){
    if(!c||!c->request||!c->session.id[0]||len>RH_PACKET||(!data&&len))return RH_INVALID;
    char path[64];cursor j;
    if(c->resume_pending)return recover(c);
    snprintf(path,sizeof path,"/v2/rooms/%s/sync",c->session.id);
    int rc=call(c,path,c->session.token,data?data:"",len,1,&j);
    if(rc==RH_IO&&c->auto_resume)return recover(c);
    if(rc){if(rc==403||rc==404||rc==410)rh_forget(c);return rc;}
    if(j.s==j.end)return RH_PROTOCOL;
    unsigned mask=*j.s++;
    if(!(mask&1)||!(mask&(1u<<c->session.slot))||(mask>>c->session.capacity))return RH_PROTOCOL;
    /* Validate the entire batch before exposing even the first frame. */
    const uint8_t *first=j.s;
    unsigned frames=0;
    while(j.s<j.end){
        if(j.end-j.s<3||++frames>32)return RH_PROTOCOL;
        unsigned sender=j.s[0],n=j.s[1]+256u*j.s[2];j.s+=3;
        if(sender>=c->session.capacity||sender==c->session.slot||!(mask&(1u<<sender))||
           !n||n>RH_PACKET||j.end-j.s<(ptrdiff_t)n)return RH_PROTOCOL;
        j.s+=n;
    }
    c->members=(uint8_t)mask;
    if(fn)while(first<j.end){
        size_t n=first[1]+256u*first[2];
        fn(ctx,*first,first+3,n);first+=3+n;
    }
    return RH_OK;
}
int rh_leave(rh_client *c){
    if(!c||!c->request||!c->session.id[0])return RH_INVALID;
    char path[64];cursor j;
    snprintf(path,sizeof path,"/v2/rooms/%s/leave",c->session.id);
    int rc=call(c,path,c->session.token,"",0,0,&j);
    rh_forget(c);return rc;
}
