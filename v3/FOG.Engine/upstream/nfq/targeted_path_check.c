#include "targeted_runtime.h"
#include "desync.h"
#include "checksum.h"
#include <stdio.h>
#include <string.h>
#include <arpa/inet.h>
#ifdef __CYGWIN__
#include <windows.h>
#endif

static void u16(uint8_t *p, size_t n) { p[0] = (uint8_t)(n >> 8); p[1] = (uint8_t)n; }
static size_t hello(uint8_t *p, const char *name)
{
    size_t n = strlen(name), end = 52;
    memset(p, 0, 256);
    p[0]=22; p[1]=3; p[2]=1; p[5]=1; p[9]=3; p[10]=3;
    p[45]=2; p[46]=0x13; p[47]=1; p[48]=1;
    u16(p+end+2,n+5); u16(p+end+4,n+3); u16(p+end+7,n);
    memcpy(p+end+9,name,n); end+=n+9;
    u16(p+50,end-52); u16(p+7,end-9); u16(p+3,end-5);
    return end;
}
static size_t packet(uint8_t *p, unsigned port, uint8_t flags, const char *host)
{
    memset(p,0,512);
    struct ip *ip=(struct ip *)p;
    struct tcphdr *tcp=(struct tcphdr *)(p+20);
    size_t length=host ? hello(p+40,host) : 0;
    ip->ip_v=4; ip->ip_hl=5; ip->ip_ttl=64; ip->ip_p=IPPROTO_TCP;
    ip->ip_src.s_addr=htonl(0xc0000201); ip->ip_dst.s_addr=htonl(0xc6336402);
    ip->ip_len=htons(40+length);
    tcp->th_sport=htons(port); tcp->th_dport=htons(443); tcp->th_off=5;
    tcp->th_seq=htonl(host ? 101 : 100); tcp->th_ack=htonl(200);
    tcp->th_flags=flags; tcp->th_win=htons(65535);
    ip4_fix_checksum(ip); tcp4_fix_checksum(tcp,20+length,&ip->ip_src,&ip->ip_dst);
    return 40+length;
}
static t_ctrack *feed(unsigned port, uint8_t flags, const char *host, bool outbound)
{
    uint8_t p[512]; size_t length=packet(p,port,flags,host);
    fog_targeted_direction(outbound);
    dpi_desync_packet(0,"1.0","1.0",p,&length);
    t_ctrack *track=NULL; bool reverse;
    if (!ConntrackPoolDoubleSearch(&params.conntrack,(struct ip *)p,NULL,
        (struct tcphdr *)(p+20),NULL,&track,&reverse)) return NULL;
    return track;
}
#define CHECK(condition) do { if (!(condition)) { fprintf(stderr,"FAIL native path line %d\n",__LINE__); goto fail; } ++checks; } while (0)
int fog_targeted_path_check(void)
{
#ifndef __CYGWIN__
    return 2;
#else
    unsigned checks=0;
    memset(&params,0,sizeof(params));
    LIST_INIT(&params.desync_profiles);
    struct desync_profile_list *base=dp_list_add(&params.desync_profiles);
    if (!base) return 2;
    base->dp.n=1; base->dp.filter_ipv4=base->dp.filter_ipv6=true;
    base->dp.desync_ttl6=0;
    CHECK(dp_fake_defaults(&base->dp));
    ConntrackPoolInit(&params.conntrack,10,60,3600,60,60);
    CHECK(fog_targeted_init());
    fog_targeted_test_sink=true;
    CHECK(!fog_targeted_profile(0) && !fog_targeted_profile(255));
    CHECK(fog_targeted_profile(1)->desync_mode==DESYNC_MULTISPLIT);
    t_ctrack *old=feed(50001,TH_SYN,NULL,true);
    CHECK(old && !old->targeted.pending);
    CHECK(feed(50001,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->dp==&base->dp);
    t_ctrack *youtube=feed(50002,TH_SYN,NULL,true);
    CHECK(youtube && feed(50002,TH_ACK|TH_PUSH,"www.youtube.com",true)->dp==&base->dp);
    t_ctrack *before_syn=feed(50009,TH_SYN,NULL,true);
    CHECK(before_syn && !before_syn->targeted.pending);
    tr_policy *p=fog_targeted_policy();
    CHECK(tr_stage(p,p->generation,1,GetTickCount64(),30000,8));
    CHECK(feed(50009,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->dp==&base->dp);
    CHECK(feed(50001,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->dp==&base->dp);
    CHECK(feed(50003,TH_SYN,NULL,true)->targeted.pending);
    unsigned sends=fog_targeted_test_sends;
    t_ctrack *fresh=feed(50003,TH_ACK|TH_PUSH,"gateway.discord.gg",true);
    CHECK(fresh && fresh->targeted.selected && fresh->dp==fog_targeted_profile(1));
    CHECK(fog_targeted_test_sends>=sends+2);
    CHECK(feed(50004,TH_SYN,NULL,true)->targeted.pending);
    CHECK(feed(50004,TH_ACK|TH_PUSH,"gateway.discord.gg.example",true)->dp==&base->dp);
    t_ctrack *cached=feed(50010,TH_SYN,NULL,true);
    CHECK(cached != NULL);
    cached->hostname=strdup("gateway.discord.gg");
    CHECK(cached->hostname && feed(50010,TH_ACK|TH_PUSH,"www.youtube.com",true)->dp==&base->dp);
    CHECK(feed(50005,TH_SYN,NULL,false) && !feed(50005,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->targeted.selected);
    struct desync_profile *pinned=fresh->dp;
    CHECK(tr_rollback(p,p->generation,GetTickCount64()));
    CHECK(feed(50003,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->dp==pinned);
    CHECK(feed(50006,TH_SYN,NULL,true) && feed(50006,TH_ACK|TH_PUSH,"gateway.discord.gg",true)->dp==&base->dp);
    CHECK(feed(50002,TH_ACK|TH_PUSH,"www.youtube.com",true)->dp==&base->dp);
    /* Exercise the actual delayed packet replay with the retained binding. */
    uint8_t data[512]; size_t len=packet(data,50003,TH_ACK|TH_PUSH,"gateway.discord.gg");
    CHECK(ReasmInit(&fresh->reasm_orig,len-40,101));
    CHECK(ReasmFeed(&fresh->reasm_orig,101,data+40,len-40));
    struct sockaddr_storage destination={0};
    struct sockaddr_in *dst=(struct sockaddr_in *)&destination;
    dst->sin_family=AF_INET; dst->sin_port=htons(443);
    dst->sin_addr.s_addr=htonl(0xc6336402);
    CHECK(rawpacket_queue(&fresh->delayed,&destination,0,"1.0","1.0",data,len,len-40));
    sends=fog_targeted_test_sends;
    CHECK(fog_targeted_replay_test(&fresh->delayed));
    CHECK(fresh->dp==pinned && fog_targeted_test_sends>=sends+2);
    ReasmClear(&fresh->reasm_orig);
    /* New fragmented or midstream-only traffic cannot acquire the candidate. */
    CHECK(tr_stage(p,p->generation,1,GetTickCount64(),30000,8));
    t_ctrack *fragment=feed(50007,TH_SYN,NULL,true);
    len=packet(data,50007,TH_ACK|TH_PUSH,"gateway.discord.gg");
    struct ip *ip=(struct ip *)data; ip->ip_len=htons(len-1); len--;
    fog_targeted_direction(true); dpi_desync_packet(0,"1.0","1.0",data,&len);
    CHECK(fragment && !fragment->targeted.selected && !fragment->targeted.pending);
    CHECK(!feed(50008,TH_ACK|TH_PUSH,"gateway.discord.gg",true));
    CHECK(tr_commit(p,p->generation,GetTickCount64()));
    CHECK(tr_revoke(p,p->generation));
    CHECK(fresh->dp==pinned);
    uint8_t udp[64]={0};
    struct ip *uip=(struct ip *)udp;
    struct udphdr *uh=(struct udphdr *)(udp+20);
    uip->ip_v=4; uip->ip_hl=5; uip->ip_ttl=64; uip->ip_p=IPPROTO_UDP;
    uip->ip_src.s_addr=htonl(0xc0000201); uip->ip_dst.s_addr=htonl(0xc6336402);
    uip->ip_len=htons(32); uh->uh_sport=htons(50011); uh->uh_dport=htons(50000); uh->uh_ulen=htons(12);
    memcpy(udp+28,"TEST",4); size_t udp_len=32;
    ip4_fix_checksum(uip); udp4_fix_checksum(uh,12,&uip->ip_src,&uip->ip_dst);
    fog_targeted_direction(true); dpi_desync_packet(0,"1.0","1.0",udp,&udp_len);
    t_ctrack *udp_track=NULL; bool reversed;
    CHECK(ConntrackPoolDoubleSearch(&params.conntrack,uip,NULL,NULL,uh,&udp_track,&reversed));
    CHECK(udp_track->dp==&base->dp && !udp_track->targeted.initialized);
    cleanup_params(&params); fog_targeted_shutdown();
    printf("PASS: %u checks in real TCP selection/replay path; one PID; raw sends captured in memory; no driver\n",checks);
    return 0;
fail:
    cleanup_params(&params); fog_targeted_shutdown();
    return 1;
#endif
}
