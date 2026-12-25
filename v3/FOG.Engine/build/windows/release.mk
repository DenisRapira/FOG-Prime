# Release build invoked after the original nfq Makefile, in a clean staging tree.
# The historical GCC __DATE__/__TIME__ strings used local wall time. The PE
# link timestamp used UTC. GCC and GNU ld both honor SOURCE_DATE_EPOCH.
release_sources := $(wildcard *.c) $(wildcard crypto/*.c) ../../targeted-recovery/policy.c
release_objects := $(release_sources:.c=.o)

$(release_objects): %.o: %.c
	SOURCE_DATE_EPOCH=1796599755 $(CC) -s $(CFLAGS) $(CFLAGS_CYGWIN) -Iwindows -c $< -o $@

.PHONY: release-cygwin
release-cygwin: $(release_objects)
	SOURCE_DATE_EPOCH=1796588991 $(CC) -s $(CFLAGS) $(CFLAGS_CYGWIN) -o winws $(release_objects) $(LIBS_CYGWIN) $(LIBS_CYGWIN64) $(RES_CYGWIN64) $(LDFLAGS) $(LDFLAGS_WIN)

.PHONY: check-native
check-native:
	$(CC) -std=gnu99 -Wall -Wextra -Werror -I. targeted_sni.c ../../targeted-recovery/test_sni.c ../../targeted-recovery/flow_evidence.c ../../targeted-recovery/policy.c -o test-sni
	./test-sni
	$(CC) -std=gnu99 -Wall -Wextra -Werror ../../targeted-recovery/policy.c ../../targeted-recovery/test_policy.c -o test-policy
	./test-policy
