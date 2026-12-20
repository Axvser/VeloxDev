using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

internal enum CompactValueKind
{
    Null,
    Text,
    Boolean,
    Integer,
    Real,
}

// 属性的规范化值：Text 用于比较与哈希，Raw 保留原始类型用于渲染数字/布尔。
