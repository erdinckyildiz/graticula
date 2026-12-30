using System;

namespace Graticula.Host.RasterFunctions;

/// <summary>A registered raster function could not answer — ADR-395. Its message is for whoever asked.</summary>
internal sealed class RasterFunctionException : Exception
{
    /// <summary>With no reason.</summary>
    public RasterFunctionException()
    {
    }

    /// <summary>With the reason.</summary>
    /// <param name="message">The reason.</param>
    public RasterFunctionException(string message)
        : base(message)
    {
    }

    /// <summary>With the reason and what lies under it.</summary>
    /// <param name="message">The reason.</param>
    /// <param name="innerException">What lies under it.</param>
    public RasterFunctionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
