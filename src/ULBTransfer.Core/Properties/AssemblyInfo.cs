using System.Runtime.CompilerServices;

// Autorise le projet de tests à atteindre les membres internal (seams de test :
// HostKeyStore.KnownHostsPathOverride, ActivityLogStore.LogFileOverride, AclHelper, etc.).
[assembly: InternalsVisibleTo("ULBTransfer.Core.Tests")]
