// Untimed diagnostic build only. Keep BOTS's own initialization and verification.
#define main bots_entry
#include "bots_main.c"
#undef main

#ifdef _OPENMP
#include <omp-tools.h>
#include <stdatomic.h>

static _Atomic unsigned team, created, completed, waits, workers;
static _Thread_local int counted;

static void implicit_task(ompt_scope_endpoint_t end, ompt_data_t *region,
                          ompt_data_t *task, unsigned size, unsigned index, int flags)
{
    if (end == ompt_scope_begin && (flags & ompt_task_implicit) && index == 0)
        team = size;
}

static void create_task(ompt_data_t *parent, const ompt_frame_t *frame,
                        ompt_data_t *child, int flags, int deps, const void *pc)
{
    if (flags & ompt_task_explicit) {
        child->value = 1;
        ++created;
    }
}

static void schedule_task(ompt_data_t *prior, ompt_task_status_t status, ompt_data_t *next)
{
    if (status == ompt_task_complete && prior && prior->value == 1) {
        ++completed;
        if (!counted) {
            counted = 1;
            ++workers;
        }
    }
}

static void sync_region(ompt_sync_region_t kind, ompt_scope_endpoint_t end,
                        ompt_data_t *region, ompt_data_t *task, const void *pc)
{
    if (kind == ompt_sync_region_taskwait && end == ompt_scope_begin)
        ++waits;
}

static int initialize(ompt_function_lookup_t lookup, int device, ompt_data_t *data)
{
    ompt_set_callback_t install = (ompt_set_callback_t)lookup("ompt_set_callback");
    return install &&
        install(ompt_callback_implicit_task, (ompt_callback_t)implicit_task) == ompt_set_always &&
        install(ompt_callback_task_create, (ompt_callback_t)create_task) == ompt_set_always &&
        install(ompt_callback_task_schedule, (ompt_callback_t)schedule_task) == ompt_set_always &&
        install(ompt_callback_sync_region, (ompt_callback_t)sync_region) == ompt_set_always;
}

ompt_start_tool_result_t *ompt_start_tool(unsigned version, const char *runtime)
{
    static ompt_start_tool_result_t tool = {initialize, NULL, {0}};
    return &tool;
}
#else
enum { team = 1, created = 0, completed = 0, waits = 0, workers = 0 };
#endif

int main(int argc, char **argv)
{
    if (bots_entry(argc, argv) || bots_result != BOTS_RESULT_SUCCESSFUL || !team)
        return 1;
#ifdef BOTS_APP_USES_ARG_CUTOFF
    extern ELM *array;
    int result = 0;
    while (result < bots_arg_size && array[result] == result)
        ++result;
#else
    extern int total_count;
    int result = total_count;
#endif
    printf("%d %u %u %u %u %u\n", result, (unsigned)team, (unsigned)created,
           (unsigned)completed, (unsigned)waits, (unsigned)workers);
    return 0;
}
