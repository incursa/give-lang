// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#import <Foundation/Foundation.h>
#import <Metal/Metal.h>

// Only buffer transport and Metal dispatch live here. The compiler generates
// the complete computation, including branch, validation and failure paths.
static int fail(NSString *where, NSError *detail) {
    fprintf(stderr, "Metal %s: %s\n", where.UTF8String,
            detail ? detail.localizedDescription.UTF8String : "unavailable");
    return 1;
}

int give_dispatch(const char *source, const uint64_t *rows, uint32_t width,
                  uint64_t *results, uint32_t count) {
    @autoreleasepool {
        id<MTLDevice> device = MTLCreateSystemDefaultDevice();
        if (!device || ![device supportsFamily:MTLGPUFamilyApple7])
            return fail(@"requires an Apple family 7 or newer GPU", nil);
        NSError *error = nil;
        id<MTLLibrary> library = [device newLibraryWithSource:@(source) options:nil error:&error];
        if (!library) return fail(@"source compilation", error);
        id<MTLFunction> function = [library newFunctionWithName:@"give_rows"];
        if (!function) return fail(@"entry", nil);
        id<MTLComputePipelineState> pipeline = [device newComputePipelineStateWithFunction:function error:&error];
        if (!pipeline) return fail(@"compute pipeline", error);
        id<MTLCommandQueue> queue = [device newCommandQueue];
        if (!queue) return fail(@"queue", nil);
        const NSUInteger chunk = 4096;
        NSUInteger threads = MIN(128, pipeline.maxTotalThreadsPerThreadgroup);
        id<MTLBuffer> input = [device newBufferWithLength:chunk * MAX(width, 1u) * sizeof(uint64_t)
                                                 options:MTLResourceStorageModeShared];
        id<MTLBuffer> output = [device newBufferWithLength:chunk * 2 * sizeof(uint64_t)
                                                  options:MTLResourceStorageModeShared];
        if (!input || !output) return fail(@"shared buffers", nil);
        NSUInteger dispatched = 0;
        for (NSUInteger start = 0; start < count; start += chunk) {
            @autoreleasepool {
                uint32_t n = (uint32_t)MIN(chunk, count - start);
                size_t bytes = n * 2 * sizeof(uint64_t);
                if (width) memcpy(input.contents, rows + start * width, n * width * sizeof(uint64_t));
                memset(output.contents, 0xff, bytes); // unread lanes must never masquerade as zero
                id<MTLCommandBuffer> command = [queue commandBuffer];
                id<MTLComputeCommandEncoder> encoder = [command computeCommandEncoder];
                if (!encoder) return fail(@"command encoder", nil);
                [encoder setComputePipelineState:pipeline];
                [encoder setBuffer:input offset:0 atIndex:0];
                [encoder setBuffer:output offset:0 atIndex:1];
                [encoder setBytes:&n length:sizeof(n) atIndex:2];
                [encoder dispatchThreadgroups:MTLSizeMake((n + threads - 1) / threads, 1, 1)
                         threadsPerThreadgroup:MTLSizeMake(threads, 1, 1)];
                [encoder endEncoding];
                [command commit];
                [command waitUntilCompleted];
                if (command.status != MTLCommandBufferStatusCompleted)
                    return fail(@"execution", command.error);
                memcpy(results + start * 2, output.contents, bytes);
                dispatched++;
            }
        }
        fprintf(stderr, "Metal device=%s rows=%u completed=%lu\n", device.name.UTF8String,
                count, (unsigned long)dispatched);
        return 0;
    }
}

// A session owns a compiled pipeline and shared staging buffers for one
// immutable input shape. One command may be pending. Only the generated Metal
// code knows what the partials, keys or expressions mean.
@interface GiveLoopSession : NSObject
@property(nonatomic, strong) id<MTLCommandQueue> queue;
@property(nonatomic, strong) id<MTLCommandBuffer> pending;
@property(nonatomic, strong) NSArray<id<MTLComputePipelineState>> *passes;
@property(nonatomic, strong) id<MTLBuffer> input, scratch, alternate, output, control;
@property(nonatomic) uint32_t count, groups;
@property(nonatomic) BOOL neighborhood, byteOutput;
// Nonzero only after a successful graph command for this exact invocation.
@property(nonatomic) uint64_t ready;
@end
@implementation GiveLoopSession
@end

static void *open_session(const char *source, uint32_t count, int transform, int first, int stages) {
    @autoreleasepool {
        if (count > 1048576) return NULL;
        id<MTLDevice> device = MTLCreateSystemDefaultDevice();
        if (!device || ![device supportsFamily:MTLGPUFamilyApple7]) {
            fail(@"requires Apple family 7 or newer", nil);
            return NULL;
        }
        NSError *error = nil;
        id<MTLLibrary> library = [device newLibraryWithSource:@(source) options:nil error:&error];
        if (!library) { fail(@"loop compilation", error); return NULL; }
        GiveLoopSession *s = [GiveLoopSession new];
        s.count = count;
        s.neighborhood = stages > 0;
        s.byteOutput = transform != 0;
        s.groups = MAX(1u, MIN(256u, (count + 255u) / 256u));
        s.queue = [device newCommandQueue];
        NSMutableArray *passes = [NSMutableArray array];
        NSArray *names = @[@"give_partition", @"give_join", @"give_map"];
        for (int i = 0; i < (stages ? stages : (transform ? 3 : 2)); i++) {
            NSString *name = stages ? [NSString stringWithFormat:@"give_step%d", first + i] : names[i];
            id<MTLFunction> f = [library newFunctionWithName:name];
            if (!f) { fail(name, nil); return NULL; }
            id<MTLComputePipelineState> p = [device newComputePipelineStateWithFunction:f error:&error];
            if (!p || p.maxTotalThreadsPerThreadgroup < 256) { fail(name, error); return NULL; }
            [passes addObject:p];
        }
        s.passes = passes;
        s.input = [device newBufferWithLength:MAX(count, 1u) options:MTLResourceStorageModeShared];
        s.output = [device newBufferWithLength:transform ? MAX(count, 1u) : 1 options:MTLResourceStorageModeShared];
        NSUInteger scratchSize = stages ? (stages >= 2 ? MAX(count, 1u) : 1) :
            s.groups * (transform ? 256 : 2) * sizeof(uint32_t);
        s.scratch = [device newBufferWithLength:scratchSize
                                         options:MTLResourceStorageModePrivate];
        if (stages > 2)
            s.alternate = [device newBufferWithLength:scratchSize options:MTLResourceStorageModePrivate];
        s.control = [device newBufferWithLength:8 options:MTLResourceStorageModeShared];
        if (!s.queue || !s.input || !s.output || !s.scratch || (stages > 2 && !s.alternate) || !s.control) {
            fail(@"loop allocation", nil);
            return NULL;
        }
        fprintf(stderr, "Metal device=%s groups=%u threads/group=256 passes=%lu\n",
                device.name.UTF8String, s.groups, (unsigned long)passes.count);
        return (__bridge_retained void *)s;
    }
}

void *give_loop_open(const char *source, uint32_t count, int transform) {
    return open_session(source, count, transform, 0, 0);
}

void *give_neighborhood_open(const char *source, uint32_t count, int first, int stages) {
    const int limit = 8; // ByteTransform.MaxPasses
    if (first < 0 || first >= limit || stages < 1 || stages > limit - first) return NULL;
    return open_session(source, count, 1, first, stages);
}

void give_loop_close(void *handle) {
    if (handle) {
        GiveLoopSession *s = (__bridge GiveLoopSession *)handle;
        [s.pending waitUntilCompleted];
        CFRelease(handle);
    }
}

// All passes use tracked resources and separate encoders. This also
// orders a producer before its consumers in the same command buffer.
static int encode_loop(GiveLoopSession *s, id<MTLCommandBuffer> command,
                       const uint8_t *input, id<MTLBuffer> previous) {
    uint32_t count = s.count;
    s.ready = 0;
    if (count && !previous) memcpy(s.input.contents, input, count);
    memset(s.control.contents, 0, 8);
    uint32_t shape[2] = { count, s.groups };
    for (NSUInteger i = 0; i < s.passes.count; ++i) {
        // Separate encoders enforce the producer/consumer boundaries
        // on these tracked resources, including the global reduction.
        id<MTLComputeCommandEncoder> encoder = [command computeCommandEncoder];
        if (!encoder) return fail(@"loop encoder", nil);
        [encoder setComputePipelineState:s.passes[i]];
        if (s.neighborhood) {
            // Each kernel overwrites every byte, including borders.
            // Never bind a pass's destination as that same pass's input.
            id<MTLBuffer> src = i == 0 ? (previous ?: s.input) : (i % 2 ? s.scratch : s.alternate);
            id<MTLBuffer> dst = i+1 == s.passes.count ? s.output : (i % 2 ? s.alternate : s.scratch);
            [encoder setBuffer:src offset:0 atIndex:0];
            [encoder setBuffer:dst offset:0 atIndex:2];
        } else {
            [encoder setBuffer:s.input offset:0 atIndex:0];
            [encoder setBuffer:s.scratch offset:0 atIndex:1];
            [encoder setBuffer:s.output offset:0 atIndex:2];
        }
        [encoder setBuffer:s.control offset:0 atIndex:3];
        [encoder setBytes:shape length:sizeof(shape) atIndex:4];
        [encoder dispatchThreadgroups:MTLSizeMake(!s.neighborhood && i == 1 ? 1 : s.groups, 1, 1)
                 threadsPerThreadgroup:MTLSizeMake(256, 1, 1)];
        [encoder endEncoding];
    }
    return 0;
}

// Submission copies the input before returning. No managed pointer is
// retained across the independent CPU work. At most one job per session.
static int begin_loop(void *handle, const uint8_t *input, uint32_t count, id<MTLBuffer> previous) {
    @autoreleasepool {
        GiveLoopSession *s = (__bridge GiveLoopSession *)handle;
        if (!s || s.pending || s.count != count || (count && !previous && !input)) return 1;
        id<MTLCommandBuffer> command = [s.queue commandBuffer];
        if (!command) return fail(@"loop command buffer", nil);
        if (encode_loop(s, command, input, previous)) return 1;
        s.pending = command;
        [command commit];
        return 0;
    }
}

int give_loop_begin(void *handle, const uint8_t *input, uint32_t count) {
    return begin_loop(handle, input, count, nil);
}

double give_host_time(void) {
    return clock_gettime_nsec_np(CLOCK_UPTIME_RAW) * 1e-9;
}

static int finish_loop(void *handle, uint8_t *output, uint32_t count, uint32_t *result,
                       double *start, double *end, uint64_t ticket) {
    @autoreleasepool {
        GiveLoopSession *s = (__bridge GiveLoopSession *)handle;
        id<MTLCommandBuffer> command = s.pending;
        if (!command || count != s.count || (count && s.byteOutput && !ticket && !output)) return 1;
        [command waitUntilCompleted];
        s.pending = nil;
        if (command.status != MTLCommandBufferStatusCompleted) return fail(@"loop execution", command.error);
        *start = command.GPUStartTime;
        *end = command.GPUEndTime;
        memcpy(result, s.control.contents, 8);
        if (ticket) {
            if (!result[0] && !result[1]) s.ready = ticket;
        } else if (s.byteOutput && count && result[0] == 0) {
            memcpy(output, s.output.contents, count);
        }
        return 0;
    }
}

int give_loop_finish(void *handle, uint8_t *output, uint32_t count, uint32_t *result,
                     double *start, double *end) {
    return finish_loop(handle, output, count, result, start, end, 0);
}

// Each graph slot owns a separate session and is written once per ticket.
// Its immutable shared output can be read concurrently by CPU and GPU.
int give_graph_run(void *handle, void *parent, const uint8_t *input, uint32_t count,
                   uint64_t ticket, uint32_t *result, double *start, double *end) {
    @autoreleasepool {
        GiveLoopSession *s = (__bridge GiveLoopSession *)handle;
        GiveLoopSession *p = (__bridge GiveLoopSession *)parent;
        if (!ticket || !s.neighborhood || s.ready == ticket || s.count != count) return -1;
        if (p && (input || s == p || !p.neighborhood || p.ready != ticket || p.pending ||
                  p.count != count || p.output.device != s.queue.device)) return -1;
        if (begin_loop(handle, input, count, p.output)) return 1;
        return finish_loop(handle, NULL, count, result, start, end, ticket);
    }
}

typedef struct {
    void *handle;
    void *parent;
    const uint8_t *input;
    uint32_t count;
} GraphStep;

// Private synchronous ABI. Reject forward references, stale external
// producers and aliases before touching any session. No partial publication.
int give_graph_batch(const GraphStep *steps, int size, uint64_t ticket, double *start, double *end) {
    @autoreleasepool {
        if (!steps || !ticket || size < 2 || size > 8 || !start || !end) return -1;
        GiveLoopSession *first = (__bridge GiveLoopSession *)steps[0].handle;
        for (int i = 0; i < size; ++i) {
            GiveLoopSession *s = (__bridge GiveLoopSession *)steps[i].handle;
            GiveLoopSession *p = (__bridge GiveLoopSession *)steps[i].parent;
            if (!s.neighborhood || s.pending || s.count != steps[i].count || s.ready == ticket ||
                s.queue.device != first.queue.device) return -1;
            BOOL external = YES;
            for (int j = 0; j < size; ++j) {
                if (j != i && steps[j].handle == steps[i].handle) return -1;
                if (p && steps[j].handle == steps[i].parent) {
                    if (j >= i) return -1;
                    external = NO;
                }
            }
            if (p ? (steps[i].input || !p.neighborhood || p.pending || p.count != s.count ||
                     p.output.device != s.queue.device || (external && p.ready != ticket))
                  : (s.count && !steps[i].input)) return -1;
        }
        id<MTLCommandBuffer> command = [first.queue commandBuffer];
        if (!command) return fail(@"graph command buffer", nil);
        for (int i = 0; i < size; ++i) {
            GiveLoopSession *s = (__bridge GiveLoopSession *)steps[i].handle;
            GiveLoopSession *p = (__bridge GiveLoopSession *)steps[i].parent;
            if (encode_loop(s, command, steps[i].input, p.output)) return 1;
        }
        [command commit];
        [command waitUntilCompleted];
        if (command.status != MTLCommandBufferStatusCompleted) return fail(@"graph execution", command.error);
        *start = command.GPUStartTime;
        *end = command.GPUEndTime;
        for (int i = 0; i < size; ++i) {
            GiveLoopSession *s = (__bridge GiveLoopSession *)steps[i].handle;
            uint64_t status;
            memcpy(&status, s.control.contents, sizeof(status));
            if (status) return -2;
        }
        for (int i = 0; i < size; ++i) {
            GiveLoopSession *s = (__bridge GiveLoopSession *)steps[i].handle;
            s.ready = ticket;
        }
        return 0;
    }
}

// A comparison reads shared storage in place. It never materializes a
// managed result and is used only outside the measured execution window.
int give_graph_read(void *handle, uint64_t ticket, uint8_t *data, uint32_t count, int compare) {
    @autoreleasepool {
        GiveLoopSession *s = (__bridge GiveLoopSession *)handle;
        if (!ticket || s.ready != ticket || s.pending || s.count != count || (count && !data)) return -1;
        if (!count) return 0;
        if (compare) return memcmp(data, s.output.contents, count) != 0;
        memcpy(data, s.output.contents, count);
        return 0;
    }
}

int give_loop_run(void *handle, const uint8_t *input, uint8_t *output, uint32_t count,
                  uint32_t *result, double *seconds) {
    double start, end;
    if (give_loop_begin(handle, input, count) ||
        give_loop_finish(handle, output, count, result, &start, &end)) return 1;
    *seconds = end - start;
    return 0;
}
