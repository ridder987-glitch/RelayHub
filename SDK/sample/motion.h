/* Example game packet: revision, X, Y. Sender identity is relay metadata. */
#ifndef MOTION_H
#define MOTION_H
#include "relayhub.h"
typedef struct { unsigned x,y,known; } avatar;
typedef struct { avatar peers[8]; unsigned malformed; } world;
static void receive_motion(void *context,unsigned slot,const uint8_t *p,size_t n){
    world *w=context;
    if(slot>=8||n!=3||p[0]!=1||p[1]>200||p[2]>120){w->malformed++;return;}
    w->peers[slot]=(avatar){p[1],p[2],1};
}
static int move_and_sync(rh_client *c,world *w,int dx,int dy){
    unsigned me=c->session.slot;
    avatar *a=&w->peers[me];
    if(!a->known)*a=(avatar){10+23*me,60,1};
    if(dx<0&&a->x>0)a->x--;else if(dx>0&&a->x<200)a->x++;
    if(dy<0&&a->y>0)a->y--;else if(dy>0&&a->y<120)a->y++;
    const uint8_t frame[]={1,(uint8_t)a->x,(uint8_t)a->y};
    int rc=rh_sync(c,frame,sizeof frame,receive_motion,w);
    if(!rc)for(unsigned i=0;i<8;i++)if(!(c->members&(1u<<i)))w->peers[i].known=0;
    return rc;
}
#endif
