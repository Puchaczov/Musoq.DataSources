# Musoq.DataSources

This project contains data sources for Musoq engine. Musoq data sources are plugins that allows musoq engine to treat external data sources as tables.

See [datasource versions](RELEASE_NOTES.md) for the stable and alpha package sets.
Follow the [Core 18 migration guide](MIGRATION.md) before upgrading a host or plugin.

## 🚀 Create Your Own Plugin

Want to create a custom plugin for Musoq? We've got you covered! Check out our comprehensive plugin development resources:

- **[📖 Plugin Development Guide](MusoqPluginsDevelopment.md)** - Complete guide with quick start, architecture, patterns, and best practices
- **[Autonomous Plugin Development Guide](MusoqAutonomousPluginDevelopment.md)** - Automation-oriented authoring guide


Whether you're integrating APIs, databases, files, or any other data source, this guide will help you build powerful, SQL-queryable plugins for Musoq in minutes.

# Data sources

- Archives (allows to treat archives as tables)
- CANBus (allows to treat CAN .dbc files and corresponding .csv files that contains records of a CAN bus as tables)
- Docker (allows to treat docker containers, images, etc as tables)
- [DotNetDiagnostics](examples/dotnet/README.md) queries .NET traces, managed heap dumps and reusable diagnostic indexes.

- FlatFile (allows to treat flat files as table)
- Json (allows to treat json files as tables)
- OpenAI (exists mainly to be combined with other plugins to allow fuzzy search by GPT models)
- SeparatedValues (allows to treat separated values files as tables)
- System (mostly utils, ranges and dual table resides here)
- Time (allows to treat time as table)
- Roslyn (allows to query C# code)

JSON discovers an exact schema from strict UTF-8 input. SeparatedValues uses authoritative typed `TABLE` contracts or bounded dynamic sampling, then streams selected rows through the current Musoq row contract. The plugin guides above include runnable examples and provider-authoring details.

### To look at the engine itself go to [Musoq](https://github.com/Puchaczov/Musoq) repository.
