// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#include <time.h>

// One private command owns the source, group table, completion counters
// and optional encoded output. The managed caller gets no partial table.
// Return 1 only for an unavailable device, 2 for a broken proof or protocol,
// 3 for a shader or pipeline failure. Always drain a committed command.
static id<MTLComputePipelineState> grouped_pipeline(id<MTLDevice> device,
        id<MTLLibrary> library, NSString *name) {
    id<MTLFunction> function = [library newFunctionWithName:name];
    if (!function) return nil;
    return [device newComputePipelineStateWithFunction:function error:nil];
}

static void grouped_dispatch(id<MTLComputeCommandEncoder> encoder,
        id<MTLComputePipelineState> pipe, uint32_t count) {
    NSUInteger width = MIN(128, pipe.maxTotalThreadsPerThreadgroup);
    [encoder setComputePipelineState:pipe];
    [encoder dispatchThreadgroups:MTLSizeMake((MAX(count, 1u) + width - 1) / width, 1, 1)
             threadsPerThreadgroup:MTLSizeMake(width, 1, 1)];
    [encoder endEncoding];
}

// A session is serial and private to its caller. Reuse only the compiled
// pipelines, queue and buffer capacity. No totals survive a new request.
@interface GiveGroupedSession : NSObject {
@public
    id<MTLComputePipelineState> collect, encode;
    id<MTLCommandQueue> queue;
    id<MTLBuffer> data, table, control, output;
    uint32_t inputBytes, rows, groups, cells, encodedBytes;
}
@end
@implementation GiveGroupedSession
@end

int give_grouped_open(const char *source, uint32_t inputBytes, uint32_t rows,
                      uint32_t groups, uint32_t cells, uint32_t encodedBytes, void **handle) {
    @autoreleasepool {
        if (!handle) return 2;
        *handle = NULL;
        if (!source || groups < 1 || groups > 4096 || cells < groups * 2 || cells > groups * 8 ||
            cells % groups || inputBytes > 32u * 1024u * 1024u ||
            rows > 1048576 || encodedBytes > 1048576) return 2;
        id<MTLDevice> device = MTLCreateSystemDefaultDevice();
        if (!device || ![device supportsFamily:MTLGPUFamilyApple7]) return 1;
        NSError *error = nil;
        id<MTLLibrary> library = [device newLibraryWithSource:@(source) options:nil error:&error];
        if (!library) {
            fprintf(stderr, "Grouped Metal compilation failed: %s\n", error.localizedDescription.UTF8String);
            return 3;
        }
        id<MTLComputePipelineState> collect = grouped_pipeline(device, library, @"give_collect");
        id<MTLComputePipelineState> encode = encodedBytes ? grouped_pipeline(device, library, @"give_encode") : nil;
        if (!collect || (encodedBytes && !encode)) return 3;
        id<MTLCommandQueue> queue = [device newCommandQueue];
        id<MTLBuffer> data = [device newBufferWithLength:MAX(inputBytes, 4u)
                                               options:MTLResourceStorageModeShared];
        id<MTLBuffer> table = [device newBufferWithLength:cells * sizeof(uint32_t)
                                                options:MTLResourceStorageModeShared];
        id<MTLBuffer> control = [device newBufferWithLength:4 * sizeof(uint32_t)
                                                  options:MTLResourceStorageModeShared];
        id<MTLBuffer> output = encodedBytes ? [device newBufferWithLength:encodedBytes
                                                                options:MTLResourceStorageModeShared] : nil;
        if (!queue || !data || !table || !control || (encodedBytes && !output)) return 1;
        GiveGroupedSession *s = [GiveGroupedSession new];
        s->collect = collect; s->encode = encode; s->queue = queue;
        s->data = data; s->table = table; s->control = control; s->output = output;
        s->rows = rows; s->groups = groups; s->cells = cells;
        s->inputBytes = inputBytes; s->encodedBytes = encodedBytes;
        *handle = (__bridge_retained void *)s;
        return 0;
    }
}

void give_grouped_close(void *handle) {
    if (handle) CFRelease(handle);
}

int give_grouped_run(void *handle, const void *input, uint32_t inputBytes,
                     uint32_t *values, uint32_t cells, uint8_t *result, uint32_t encodedBytes,
                     double *deviceSeconds, double *transferSeconds) {
    @autoreleasepool {
        GiveGroupedSession *s = (__bridge GiveGroupedSession *)handle;
        if (!s || (!input && inputBytes) || !values || (!result && encodedBytes) ||
            s->inputBytes != inputBytes || s->cells != cells || s->encodedBytes != encodedBytes) return 2;
        id<MTLBuffer> data = s->data, table = s->table, control = s->control, output = s->output;
        uint32_t rows = s->rows;
        uint64_t start = clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW);
        if (inputBytes) memcpy(data.contents, input, inputBytes);
        memset(table.contents, 0, table.length);
        memset(control.contents, 0, control.length);
        uint64_t staging = clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW) - start;
        id<MTLCommandBuffer> command = [s->queue commandBuffer];
        id<MTLComputeCommandEncoder> first = [command computeCommandEncoder];
        if (!first) return 1;
        [first setBuffer:data offset:0 atIndex:0];
        [first setBuffer:table offset:0 atIndex:1];
        [first setBuffer:control offset:0 atIndex:2];
        [first setBytes:&rows length:sizeof(rows) atIndex:3];
        grouped_dispatch(first, s->collect, rows);
        if (encodedBytes) {
            id<MTLComputeCommandEncoder> second = [command computeCommandEncoder];
            if (!second) return 1;
            [second setBuffer:table offset:0 atIndex:0];
            [second setBuffer:output offset:0 atIndex:1];
            [second setBuffer:control offset:0 atIndex:2];
            grouped_dispatch(second, s->encode, s->groups);
        }
        [command commit];
        [command waitUntilCompleted];
        if (command.status != MTLCommandBufferStatusCompleted) {
            if ([command.error.domain isEqualToString:MTLCommandBufferErrorDomain] &&
                (command.error.code == MTLCommandBufferErrorOutOfMemory ||
                 command.error.code == MTLCommandBufferErrorNotPermitted)) return 1;
            return 2;
        }
        const uint32_t *state = control.contents;
        if (state[0] != rows || state[1] || state[2] != 1 || state[3] != (encodedBytes ? s->groups : 0u))
            return 2;
        start = clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW);
        memcpy(values, table.contents, table.length);
        if (encodedBytes) memcpy(result, output.contents, encodedBytes);
        if (transferSeconds)
            *transferSeconds = (staging + clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW) - start) * 1e-9;
        if (deviceSeconds) *deviceSeconds = command.GPUEndTime - command.GPUStartTime;
        return 0;
    }
}

int give_grouped(const char *source, const void *input, uint32_t inputBytes, uint32_t rows,
                 uint32_t groups, uint32_t *values, uint32_t cells,
                 uint8_t *result, uint32_t encodedBytes) {
    void *handle = NULL;
    int code = give_grouped_open(source, inputBytes, rows, groups, cells, encodedBytes, &handle);
    if (code) return code;
    code = give_grouped_run(handle, input, inputBytes, values, cells, result, encodedBytes, NULL, NULL);
    give_grouped_close(handle);
    return code;
}
