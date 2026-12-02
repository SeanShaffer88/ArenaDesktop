using Xunit;

// ArenaDesktop is single-instance (a named mutex in App.xaml.cs): two UI
// tests launching it at the same time would not get two apps, they would
// fight over one. The whole UI suite therefore runs sequentially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
