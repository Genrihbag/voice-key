#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

// Only this worker joins the job, before loading weights or initializing CUDA.
static bool apply_limits() {
    wchar_t setting[2]={};
    int tier=1;
    if(GetEnvironmentVariableW(L"VOICEKEY_BUDGET",setting,2)==1 && setting[0]>=L'0' && setting[0]<=L'2')
        tier=setting[0]-L'0';
    HANDLE job=CreateJobObjectW(nullptr,nullptr);
    if(!job)return false;
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION memory{};
    memory.BasicLimitInformation.LimitFlags=JOB_OBJECT_LIMIT_PROCESS_MEMORY;
    memory.ProcessMemoryLimit=SIZE_T(4+2*tier)<<30;
    JOBOBJECT_CPU_RATE_CONTROL_INFORMATION cpu{};
    cpu.ControlFlags=JOB_OBJECT_CPU_RATE_CONTROL_ENABLE|JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP;
    cpu.CpuRate=2500*(tier+1);
    const bool ok=SetInformationJobObject(job,JobObjectExtendedLimitInformation,&memory,sizeof(memory))
        && SetInformationJobObject(job,JobObjectCpuRateControlInformation,&cpu,sizeof(cpu))
        && AssignProcessToJobObject(job,GetCurrentProcess());
    CloseHandle(job);
    if(ok)SetPriorityClass(GetCurrentProcess(),BELOW_NORMAL_PRIORITY_CLASS);
    return ok;
}
