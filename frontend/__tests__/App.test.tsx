/**
 * @format
 */

import React from 'react';
import ReactTestRenderer from 'react-test-renderer';
import App from '../App';
jest.mock(
  'react-native-safe-area-context',
  () => require('react-native-safe-area-context/jest/mock').default,
);

jest.mock('../src/api', () => ({
  ...jest.requireActual('../src/api'),
  request: jest.fn().mockResolvedValue({ items: [], nextCursor: null }),
}));
jest.useFakeTimers();

test('shows four navigation tabs and explains guest access to personal data', async () => {
  let renderer: ReactTestRenderer.ReactTestRenderer;
  await ReactTestRenderer.act(() => {
    renderer = ReactTestRenderer.create(<App />);
  });
  await ReactTestRenderer.act(async () => {
    jest.advanceTimersByTime(350);
  });
  const tabs = Array.from(
    new Map(
      renderer!.root
        .findAll(
          n =>
            n.props.accessibilityRole === 'tab' &&
            typeof n.props.onPress === 'function',
        )
        .map(n => [n.props.accessibilityLabel, n]),
    ).values(),
  );
  expect(tabs.map(t => t.props.accessibilityLabel)).toEqual([
    'Рецепты',
    'Избранное',
    'Покупки',
    'Профиль',
  ]);
  await ReactTestRenderer.act(async () => {
    tabs[1].props.onPress();
  });
  expect(
    renderer!.root.findAll(t => t.props.children === 'Соберите свою коллекцию')
      .length > 0,
  ).toBe(true);
  await ReactTestRenderer.act(async () => {
    tabs[3].props.onPress();
  });
  expect(
    renderer!.root.findAll(t => t.props.children === 'Ваша книга вкусов')
      .length > 0,
  ).toBe(true);
  await ReactTestRenderer.act(async () => {
    renderer!.unmount();
  });
});
