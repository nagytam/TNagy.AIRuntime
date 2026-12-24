# IQ tester

A command line app that asks every model the local providers offer the same 300 multiple-choice questions and estimates an
IQ for each. It follows the design of the SingularityDashboard IQ test: each question has a difficulty, the answers are fitted
with an ability estimate on a grid, and the IQ is `100 + 15 × ability`.

- 300 questions in 12 areas of 25. The first ten: number series, matrices and patterns, analogies and classification, logic and
  deduction, arithmetic and word problems, algebra and geometry, probability and statistics, vocabulary and grammar, reading and
  critical thinking, science and general knowledge. Two areas, where people clearly outperform language models, were added in
  version 2: spatial and physical reasoning, and social reasoning and practical common sense. Five options each, one correct.
- Scale: each question has an estimated human accuracy. The difficulties are set so that an average human (ability 0) has
  that accuracy, so the average human scores 100. These estimates are judgements made when the bank was written, not measured
  human data, so the IQ is an estimate on the familiar scale, not a clinically normed IQ.
- Each model is asked with reasoning switched off, at temperature 0, and must reply with a letter. A reply without a letter,
  a timeout and a failed request count as wrong.

```bash
dotnet run --project tools/IqTester -- --list                      # models the providers offer
dotnet run --project tools/IqTester -- --model qwen3.5:4b          # one model (name part, repeatable)
dotnet run --project tools/IqTester -- --limit 20 --timeout 120    # smaller run
dotnet run --project tools/IqTester -- --out results/run.json      # result file (default: results/iq-results-<time>.json)
```

The result file holds the scores of every scored model, best first, with the area profile and every exchange (question, reply,
chosen option and outcome). Results of the 2026-12-22 run are in `results/iq-results-20261222.json`; that run used the 250-question bank (version 1). The
benchmark database marks those scores for re-measurement on the 300-question bank.
