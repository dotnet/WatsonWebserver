namespace WatsonWebserver.Core
{
    /// <summary>
    /// A forward-only request body that can report when it has been read to its end.
    /// </summary>
    internal interface IStreamingRequestBody
    {
        /// <summary>
        /// True once the client has finished sending the body and every byte has been read.
        /// </summary>
        bool IsDrained { get; }
    }
}
