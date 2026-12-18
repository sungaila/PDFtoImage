namespace PDFtoImage.Parallel
{
    /// <summary>Controls how PDFs, raw pixels and encoded images cross process boundaries.</summary>
    public enum ProcessorTransferMode
    {
        /// <summary>
        /// Buffer PDF streams in memory and copy PDFs, bitmap pixels and encoded images through local IPC pipes.
        /// This is the default and is subject to the IPC message size limit.
        /// </summary>
        Ipc = 0,

        /// <summary>
        /// Workers read the original PDF or a temporary copy. They render raw pixels into a file-backed
        /// memory map or write an encoded image to a temporary file. The host copies the result and deletes temporary files.
        /// Use <see cref="ProcessorOptions.TempDirectory"/> to select the directory.
        /// </summary>
        MemoryMappedFile = 1
    }
}