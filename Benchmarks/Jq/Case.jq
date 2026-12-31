def scores:
  inputs
  | select(. >= 0)
  | . * 3 - 7
  | select(. < 1000000)
  | . * 2 + 1;

reduce (if $take then limit(10; scores) else scores end) as $score
  (0; . + $score)
