namespace VeloxDev.WorkflowSystem;


/// <summary>Why a connection check did not pass.</summary>
public enum ConnectionRejectReason
{
    /// <summary>The check passed.</summary>
    None = 0,

    /// <summary>The sender's channel does not allow sending.</summary>
    SenderCannotSend = 1,

    /// <summary>The receiver's channel does not allow receiving.</summary>
    ReceiverCannotReceive = 2,

    /// <summary>Both ports belong to the same node.</summary>
    SameNode = 3,

    /// <summary><see cref="ITreeHelper.ValidateConnection"/> refused the pair.</summary>
    RejectedByRule = 4,

    /// <summary>A <see cref="WorkflowInput.PreviewValidating"/> subscriber refused the candidate for this preview only.</summary>
    RejectedByHost = 5,
}
