#include "targeted_runtime.h"
#include "targeted_sni.h"
#include "desync.h"
#include <string.h>

static bool enabled, outbound_packet;
static tr_policy policy;
static struct desync_profile gateway_multisplit;
bool fog_targeted_test_sink;
unsigned fog_targeted_test_sends;

bool fog_targeted_init(void)
{
    if (enabled) return false;
    memset(&gateway_multisplit, 0, sizeof(gateway_multisplit));
    dp_init(&gateway_multisplit);
    gateway_multisplit.n = 10001;
    gateway_multisplit.filter_ipv4 = gateway_multisplit.filter_ipv6 = true;
    gateway_multisplit.desync_ttl6 = 0;
    gateway_multisplit.desync_mode = DESYNC_MULTISPLIT;
    gateway_multisplit.splits[0].marker = PM_ABS;
    gateway_multisplit.splits[0].pos = 1;
    gateway_multisplit.split_count = 1;
    /* No SYN modifications, mutable hostlists, arbitrary payloads, or UDP modes.
     * Equivalent to --dpi-desync=multisplit --dpi-desync-split-pos=1. */
    if (!dp_fake_defaults(&gateway_multisplit)) { dp_clear(&gateway_multisplit); return false; }
    tr_init(&policy);
    enabled = true;
    return true;
}

bool fog_targeted_enabled(void) { return enabled; }
tr_policy *fog_targeted_policy(void) { return enabled ? &policy : NULL; }
void fog_targeted_direction(bool outbound) { outbound_packet = outbound; }
struct desync_profile *fog_targeted_profile(unsigned id)
{
    return enabled && id == FOG_GATEWAY_MULTISPLIT_1 ? &gateway_multisplit : NULL;
}
void fog_targeted_shutdown(void)
{
    if (enabled) dp_clear(&gateway_multisplit);
    enabled = outbound_packet = fog_targeted_test_sink = false;
}

struct desync_profile *fog_targeted_select(t_ctrack *t, bool reverse,
    const struct tcphdr *tcp, const uint8_t *payload, size_t length,
    struct desync_profile *baseline, uint64_t now)
{
    if (!enabled || !t || !tcp) return baseline;
    if (!t->targeted.initialized)
    {
        /* First observation must be the genuine outbound SYN, never SYN/ACK or
         * a hostname imported from the Engine's IP cache. */
        bool birth = outbound_packet && !reverse && tcp->th_flags == TH_SYN &&
            !length && !t->pcounter_reply && t->pcounter_orig <= 1 && ntohs(tcp->th_dport) == 443;
        tr_observe(&policy, &t->targeted, IPPROTO_TCP, birth, tcp->th_flags,
            length, baseline, 0, now);
        t->targeted_isn = ntohl(tcp->th_seq);
    }
    if (t->targeted.selected) return fog_targeted_profile(t->targeted.decision);
    if (!t->targeted.pending || reverse) return baseline;
    if (tcp->th_flags & TH_SYN)
    {
        if (length || ntohl(tcp->th_seq) != t->targeted_isn)
            tr_classify(&policy, &t->targeted, TR_AMBIGUOUS, NULL, 0, now);
        return baseline;
    }
    if (!length) return baseline;
    bool first = outbound_packet && ntohs(tcp->th_dport) == 443 &&
        ntohl(tcp->th_seq) == t->targeted_isn + 1 && t->pdcounter_orig == 1 &&
        !(tcp->th_flags & (TH_FIN | TH_RST | TH_URG));
    fog_hello_result hello = first ? fog_classify_discord_hello(payload, length) : FOG_HELLO_INVALID;
    static const unsigned char host[] = "gateway.discord.gg";
    /* Fragmented TLS records deliberately stay on the original path. We cannot
     * retrospectively change packets that baseline already processed. */
    uint32_t id = tr_classify(&policy, &t->targeted,
        hello == FOG_HELLO_DISCORD ? TR_VALID_TLS_SNI : TR_AMBIGUOUS,
        host, sizeof(host) - 1, now);
    return t->targeted.selected ? fog_targeted_profile(id) : baseline;
}
