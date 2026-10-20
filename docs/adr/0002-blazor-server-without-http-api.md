# Blazor Interactive Server without an HTTP API

The UI uses Blazor's Interactive Server render mode, and components call `LeetCoach.Core` services directly. There is deliberately no REST API. With a single user on `localhost`, Server mode's costs (a persistent SignalR circuit, server round-trips) don't matter, and dropping the API layer roughly halves the plumbing so effort goes into the scheduler. Don't add an API "for the hosted version" unless a non-Blazor client actually needs one. If hosting load ever demands it, individual components can move to WebAssembly and gain an API then.
