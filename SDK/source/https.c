#include "relayhub.h"
#include <curl/curl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

struct rh_https {
    CURL *easy;
    char url[256],pin[53],ca[512];
};
typedef struct { uint8_t *p; size_t capacity,used; } sink;
static size_t write_response(char *data,size_t size,size_t n,void *user){
    sink *s=user;
    if(!size||n>(s->capacity-s->used)/size)return 0;
    memcpy(s->p+s->used,data,size*n);
    s->used+=size*n;
    return size*n;
}
rh_https *rh_open(const char *url,const char *pin,const char *ca_file){
    if(!url||!pin||!ca_file||!ca_file[0]||strncmp(url,"https://",8)||!url[8]||
        strlen(url)>=256||strpbrk(url+8,"@/?#\\ \t\r\n")||strlen(ca_file)>=512||
        strlen(pin)!=52||strncmp(pin,"sha256//",8)||pin[51]!='='||
        strspn(pin+8,"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/")!=43)return NULL;
    rh_https *h=calloc(1,sizeof *h);
    if(!h)return NULL;
    if(!(h->easy=curl_easy_init())){free(h);return NULL;}
    strcpy(h->url,url);strcpy(h->pin,pin);strcpy(h->ca,ca_file);return h;
}
void rh_close(rh_https *h){if(h){curl_easy_cleanup(h->easy);free(h);}}
int rh_curl(void *ctx,const char *path,const char *token,const void *body,size_t len,int binary,uint8_t *out,size_t *outlen){
    rh_https *h=ctx;
    if(!h||!path||path[0]!='/'||strlen(path)>127||len>RH_PACKET||(!body&&len)||!out||!outlen||
        (token&&(strlen(token)!=64||strspn(token,"0123456789abcdefABCDEF")!=64)))return RH_INVALID;
    char url[384],bearer[96];
    snprintf(url,sizeof url,"%s%s",h->url,path);
    long status=0;
    sink output={out,*outlen,0};
    CURL *easy=h->easy;
    struct curl_slist *headers=NULL,*next;
    int result=RH_IO;
    curl_easy_reset(easy);
#define SET(k,v) do{if(curl_easy_setopt(easy,k,v)!=CURLE_OK)goto finish;}while(0)
#define HEADER(s) do{next=curl_slist_append(headers,s);if(!next)goto finish;headers=next;}while(0)
    SET(CURLOPT_URL,url);
    SET(CURLOPT_SSL_VERIFYPEER,1L); SET(CURLOPT_SSL_VERIFYHOST,2L);
    SET(CURLOPT_SSLVERSION,(long)CURL_SSLVERSION_TLSv1_2);
    SET(CURLOPT_CAINFO,h->ca);
    SET(CURLOPT_PINNEDPUBLICKEY,h->pin);
    SET(CURLOPT_FOLLOWLOCATION,0L); SET(CURLOPT_PROXY,"");
    SET(CURLOPT_HTTP_VERSION,(long)CURL_HTTP_VERSION_1_1);
    SET(CURLOPT_NOSIGNAL,1L);
    SET(CURLOPT_CONNECTTIMEOUT_MS,5000L);SET(CURLOPT_TIMEOUT_MS,9000L);
    SET(CURLOPT_WRITEFUNCTION,write_response);SET(CURLOPT_WRITEDATA,&output);
    if(token){snprintf(bearer,sizeof bearer,"Authorization: Bearer %s",token);HEADER(bearer);}
    if(body){
        HEADER(binary?"Content-Type: application/octet-stream":"Content-Type: application/json");
        HEADER("Expect:");
        SET(CURLOPT_POSTFIELDSIZE,(long)len);
        SET(CURLOPT_POSTFIELDS,(char *)body);
    }
    SET(CURLOPT_HTTPHEADER,headers);
    if(curl_easy_perform(easy)==CURLE_OK&&curl_easy_getinfo(easy,CURLINFO_RESPONSE_CODE,&status)==CURLE_OK&&status>0)
        result=(int)status;
finish:
    *outlen=output.used;
    curl_easy_reset(easy);
    curl_slist_free_all(headers);
    return result;
#undef SET
#undef HEADER
}
