# Third-party references

The One Billion Row Challenge originated with Gunnar Morling. Its challenge repository, Java baseline and generator are Apache-2.0. The baseline was used for differential verification. The pinned upstream generator was used unmodified for a 100M input-sensitivity experiment. The Java source, weather-station list and generated files are absent from this repository. [Official repository](https://github.com/gunnarmorling/1brc) · [Generator and license header](https://github.com/gunnarmorling/1brc/blob/db064194be375edc02d6dbcd21268ad40f7e2869/src/main/java/dev/morling/onebrc/CreateMeasurements.java)

The published benchmark candidate references independent .NET implementations by buybackoff and myquay in the prior-art bibliography. Both repositories identify their source license as MIT. Their implementation code is absent from this repository.

The core build uses the Microsoft .NET SDK and framework reference packs as external prerequisites. The runner uses Node.js. Custom PNG regeneration uses Python and Pillow as external prerequisites. The optional microbenchmark restores [BenchmarkDotNet](https://github.com/dotnet/BenchmarkDotNet/blob/master/LICENSE.md) and the dependencies pinned in its [NuGet lock file](../benchmarks/Microbenchmarks/packages.lock.json). These tools and packages are restored or installed separately.
