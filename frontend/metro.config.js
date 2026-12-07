const { getDefaultConfig, mergeConfig } = require('@react-native/metro-config');

/**
 * Metro configuration
 * https://reactnative.dev/docs/metro
 *
 * @type {import('@react-native/metro-config').MetroConfig}
 */
const fs = require('fs');
const path = require('path');
const modules = fs.realpathSync(path.join(__dirname, 'node_modules'));
const config = {
  watchFolders: [modules],
  resolver: {nodeModulesPaths: [modules]},
};

module.exports = mergeConfig(getDefaultConfig(__dirname), config);
