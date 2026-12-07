import { parseIngredients } from '../src/api';
test('parses Russian decimal quantities and preserves recipe editor units', () => {
  expect(
    parseIngredients('Мука; 200; г\nСахар; 1,5; ч. л.\nСоль; 0; по вкусу'),
  ).toEqual([
    { name: 'Мука', amount: 200, unit: 'g' },
    { name: 'Сахар', amount: 1.5, unit: 'tsp' },
    { name: 'Соль', amount: 0, unit: 'to_taste' },
  ]);
});
test.each(['Мука; -1; г', 'Мука; не число; г', 'Мука; 1; мешок', 'Мука; ; г'])(
  'rejects invalid ingredient: %s',
  line => {
    expect(() => parseIngredients(line)).toThrow();
  },
);
