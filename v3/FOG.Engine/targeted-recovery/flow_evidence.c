#include "flow_evidence.h"
#include "targeted_sni.h"

uint32_t tr_apply_original_client_hello(tr_policy *p, tr_flow *f,
                                      const uint8_t *record, size_t length,
                                      bool unambiguous_original_stream, uint64_t now)
{
    static const unsigned char verified_host[] = "gateway.discord.gg";
    if (!unambiguous_original_stream)
        return tr_classify(p, f, TR_AMBIGUOUS, NULL, 0, now);
    switch (fog_classify_discord_hello(record, length)) {
        case FOG_HELLO_INCOMPLETE:
            return tr_classify(p, f, TR_INCOMPLETE, NULL, 0, now);
        case FOG_HELLO_DISCORD:
            return tr_classify(p, f, TR_VALID_TLS_SNI, verified_host, sizeof(verified_host) - 1, now);
        case FOG_HELLO_OTHER:
            return tr_classify(p, f, TR_NOT_TLS, NULL, 0, now);
        default:
            return tr_classify(p, f, TR_INVALID, NULL, 0, now);
    }
}
