import { NativeModules } from 'react-native';

const bridge = NativeModules.DeviceBridge;
export const API = (bridge?.apiOrigin ?? 'http://10.0.2.2:18080') + '/api/v1';
const hosted = API.startsWith('https://');
export type User = {
  id: string;
  login: string;
  email: string;
  displayName: string;
};
export type Tokens = {
  accessToken: string;
  refreshToken: string;
  accessExpiresAt: string;
  user: User;
};
export type Ingredient = { name: string; amount: number; unit: string };
export type Recipe = {
  id: string;
  title: string;
  cookTimeMin: number;
  servings: number;
  tags: string[];
  ingredients: Ingredient[];
  steps: string[];
  authorId: string | null;
  photoId: string | null;
  difficulty: string;
  visibility: string;
  version: number;
};
export type Item = Ingredient & {
  id: string;
  checked: boolean;
  recipeId?: string;
};
export type Shopping = {
  id: string;
  userId: string;
  items: Item[];
  version: number;
};
export type Photo = { uri: string; type: string; name: string };
export class ApiError extends Error {
  constructor(message: string, public status = 0) {
    super(message);
  }
}
let session: Tokens | null = null;
let listener: ((value: Tokens | null) => void) | undefined;
let refreshing: Promise<void> | null = null;
export const currentSession = () => session;
export function observeSession(fn: typeof listener) {
  listener = fn;
  return () => {
    listener = undefined;
  };
}
export async function setSession(value: Tokens | null) {
  await bridge?.saveSession(value ? JSON.stringify(value) : null);
  session = value;
  listener?.(value);
}
export async function restoreSession() {
  const raw = await bridge?.loadSession();
  if (raw) {
    try {
      const v = JSON.parse(raw);
      if (v.accessToken && v.refreshToken && v.user?.id) {
        session = v;
        listener?.(v);
      }
    } catch {
      await setSession(null);
    }
  }
}
async function send(
  path: string,
  method: string,
  body?: unknown,
  token?: string,
) {
  const controller = new AbortController();
  const timeout = hosted ? 90000 : path.startsWith('/orders') ? 35000 : 15000;
  const timer = setTimeout(() => controller.abort(), timeout);
  try {
    const multipart = body instanceof FormData;
    const response = await fetch(API + path, {
      method,
      signal: controller.signal,
      headers: {
        ...(body && !multipart ? { 'Content-Type': 'application/json' } : {}),
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
      body:
        body === undefined
          ? undefined
          : multipart
          ? (body as FormData)
          : JSON.stringify(body),
    });
    const text = await response.text();
    let data;
    try {
      data = text ? JSON.parse(text) : undefined;
    } catch {
      data = undefined;
    }
    if (!response.ok) {
      throw new ApiError(
        data?.title ||
          (response.status === 429
            ? 'Слишком много попыток. Подождите минуту.'
            : response.status === 404
            ? 'Запись не найдена.'
            : 'Не удалось выполнить запрос.'),
        response.status,
      );
    }
    return data;
  } catch (error) {
    if (error instanceof ApiError) {
      throw error;
    }
    throw new ApiError(
      hosted
        ? 'Нет связи с сервером. Проверьте интернет и повторите через минуту.'
        : 'Нет связи с сервером. Проверьте, запущен ли Docker, и повторите.',
    );
  } finally {
    clearTimeout(timer);
  }
}
export async function request<T>(
  path: string,
  method = 'GET',
  body?: unknown,
): Promise<T> {
  try {
    return await send(path, method, body, session?.accessToken);
  } catch (error) {
    if (
      !(error instanceof ApiError) ||
      error.status !== 401 ||
      !session ||
      ['/auth/login', '/auth/register', '/auth/refresh'].includes(path)
    ) {
      throw error;
    }
    if (!refreshing) {
      const before = session;
      refreshing = (async () => {
        try {
          const next = await send('/auth/refresh', 'POST', {
            refreshToken: before.refreshToken,
          });
          await setSession(next);
        } catch (e) {
          if (e instanceof ApiError && e.status === 401) {
            await setSession(null);
          }
          throw e;
        }
      })().finally(() => {
        refreshing = null;
      });
    }
    await refreshing;
    return send(path, method, body, session?.accessToken);
  }
}
export async function pickPhoto(): Promise<Photo | null> {
  if (!bridge) {
    throw new ApiError('Выбор фото доступен в Android-приложении.');
  }
  return bridge.pickPhoto();
}
export const units: Record<string, string> = {
  g: 'г',
  kg: 'кг',
  ml: 'мл',
  l: 'л',
  pc: 'шт',
  tsp: 'ч. л.',
  tbsp: 'ст. л.',
  to_taste: 'по вкусу',
};
export function parseIngredients(text: string): Ingredient[] {
  const aliases: Record<string, string> = {
    г: 'g',
    кг: 'kg',
    мл: 'ml',
    л: 'l',
    шт: 'pc',
    'ч. л.': 'tsp',
    'ст. л.': 'tbsp',
    'по вкусу': 'to_taste',
  };
  return text
    .split('\n')
    .filter(s => s.trim())
    .map(line => {
      const [name, count, rawUnit] = line.split(';').map(s => s.trim());
      const amount = Number(count?.replace(',', '.'));
      const unit = aliases[rawUnit] || rawUnit;
      if (
        !name ||
        !count ||
        !Number.isFinite(amount) ||
        amount < 0 ||
        !(unit in units)
      ) {
        throw new ApiError(
          'Ингредиенты: каждая строка в формате «Название; количество; единица», например «Мука; 200; г».',
        );
      }
      return { name, amount, unit };
    });
}
